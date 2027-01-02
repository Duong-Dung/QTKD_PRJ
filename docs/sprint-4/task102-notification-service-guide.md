# Hướng dẫn Hệ thống Thông báo bất đồng bộ (TASK-102 - PB-31 - Sprint 4)

Tài liệu bàn giao kỹ thuật cho phân hệ **Notification Service (Backend)** thuộc **TASK-102 (PB-31)**, cung cấp đầy đủ thông tin về lược đồ cơ sở dữ liệu & migration trên PostgreSQL, danh sách sự kiện Outbox lắng nghe, cơ chế background job nhắc hợp đồng sắp hết hạn có chống gửi trùng, hợp đồng REST API cho Frontend (**TASK-103**), và kết quả kiểm chứng build/test thực tế.

---

## 1. Kiến trúc tổng quan & Tái sử dụng hạ tầng có sẵn

Module `Qtkd.Modules.Notification` tuân thủ kiến trúc Modular Monolith của hệ thống và **không tạo tham chiếu chéo trực tiếp** sang `Workflow`, `Contracts`, `Payments`, `Pricing` hay `ESign`:

- **Tái sử dụng Outbox Pattern (TASK-99)**:
  - `WorkflowSubmissionService`, `WorkflowDecisionService` và `ESignService` phát sự kiện bất đồng bộ thông qua `IOutboxPublisher.EnqueueAsync(...)` vào bảng `outbox.outbox_messages`.
  - `OutboxProcessorHostedService` / `OutboxProcessor` tự động phân phối sự kiện (kèm retry exponential backoff) tới 7 `IOutboxEventHandler` đăng ký trong module `Notification`.
  - Sự kiện Workflow chỉ được ghi vào Outbox **sau khi** transaction/unit-of-work phê duyệt đã commit thành công, nên không ảnh hưởng tới khóa hàng `FOR UPDATE NOWAIT`, Audit Trail hay rollback nghiệp vụ.
- **Tra cứu ngữ cảnh liên module không tạo tham chiếu vòng**:
  - Hợp đồng đọc dữ liệu `INotificationDocumentLookup` đặt tại `src/BuildingBlocks/Contracts/NotificationContracts.cs`.
  - Adapter triển khai `NotificationDocumentLookup` đặt tại composition root `src/Api/Persistence/NotificationDocumentLookup.cs` (sử dụng `QtkdDbContext` và `PaymentsDbContext` ở chế độ `AsNoTracking`).
- **Tái sử dụng bộ phân tích Cron (`DailyCronSchedule`)**:
  - Job nhắc hợp đồng sắp hết hạn chạy qua `ContractExpiryReminderHostedService` độc lập, tái sử dụng `DailyCronSchedule` & `TimeProvider` từ `Qtkd.BuildingBlocks.Scheduling` (không ghi đè đăng ký `IDailyStatusTransitionHandler` của module `Pricing`).

---

## 2. Schema & EF Core Migration trên PostgreSQL

- **DbContext**: `NotificationDbContext` (`src/Modules/Notification/Persistence/NotificationDbContext.cs`), cấu hình qua `PostgresDbContextOptions.Configure(options, connectionString, "notifications")` (snake_case + lịch sử migration `notifications.__ef_migrations_history`).
- **Migration**: `src/Modules/Notification/Migrations/20261230090000_InitialNotificationSchema.cs` (`20261230090000_InitialNotificationSchema`).
- **Tự động chạy migration khi khởi động**: Đã đăng ký `NotificationDbContext.Database.Migrate()` trong `PersistenceExtensions.ApplyQtkdMigrations` (`src/Api/Extensions/PersistenceExtensions.cs`).

### Bảng `notifications.notifications`

| Cột | Kiểu PostgreSQL | Ràng buộc | Ý nghĩa |
|---|---|---|---|
| `id` | `uuid` | PK (`pk_notifications`) | Khóa chính UUID v7 |
| `user_id` | `uuid` | `NOT NULL` | ID người nhận thông báo |
| `title` | `varchar(256)` | `NOT NULL` | Tiêu đề ngắn gọn |
| `content` | `varchar(1000)` | `NOT NULL` | Nội dung chi tiết thông báo |
| `type` | `varchar(50)` | `NOT NULL`, `CHECK (length(trim(type)) > 0)` | Loại thông báo chuẩn (`NotificationTypes`) |
| `entity_type` | `varchar(50)` | `NULL` | Loại đối tượng liên quan (`Contract`, `Addendum`, `PriceList`, `PaymentStatement`) |
| `entity_id` | `uuid` | `NULL` | ID hồ sơ liên quan |
| `is_read` | `boolean` | `NOT NULL DEFAULT false` | Trạng thái đã đọc |
| `read_at` | `timestamptz` | `NULL` | Thời điểm UTC đánh dấu đã đọc |
| `action_url` | `varchar(500)` | `NULL` | Đường dẫn điều hướng gợi ý cho Frontend |
| `deduplication_key` | `varchar(200)` | `NULL` | Khóa chống gửi trùng (Outbox retry & nhắc hết hạn HĐ) |
| `created_at` | `timestamptz` | `NOT NULL` | Thời điểm tạo thông báo (UTC) |
| `updated_at` | `timestamptz` | `NULL` | Thời điểm cập nhật gần nhất (UTC) |

### Danh sách Index

| Tên Index | Cột | Loại / Điều kiện | Mục đích |
|---|---|---|---|
| `ix_notifications_user_read_created` | `(user_id, is_read, created_at)` | B-Tree | Tăng tốc đếm `unreadCount` và lọc `unreadOnly=true` theo thứ tự mới nhất |
| `ix_notifications_user_created` | `(user_id, created_at)` | B-Tree | Tăng tốc phân trang danh sách thông báo của người dùng |
| `ix_notifications_entity` | `(entity_type, entity_id)` | B-Tree | Tra cứu thông báo theo hồ sơ nghiệp vụ |
| `uq_notifications_deduplication_key` | `(deduplication_key)` | **Unique Partial** (`WHERE deduplication_key IS NOT NULL`) | Bảo đảm chống gửi trùng nguyên tử ở tầng PostgreSQL |

---

## 3. Danh sách sự kiện bất đồng bộ (Outbox) lắng nghe & người nhận

### Các hằng số `OutboxEventTypes`

Định nghĩa tại `src/BuildingBlocks/Outbox/OutboxServices.cs`:

| `event_type` | Nguồn phát | Handler trong `Notification` | `Notification.Type` | Người nhận thực tế |
|---|---|---|---|---|
| `Workflow.StepAssigned` | `WorkflowSubmissionService.SubmitAsync` (bước 1) và `WorkflowDecisionService.DecideAsync` (chuyển bước N+1) | `WorkflowStepAssignedNotificationHandler` | `WorkflowPending` | `assigneeUserId` (người duyệt bước hiện tại) |
| `Workflow.Approved` | `WorkflowDecisionService.DecideAsync` (duyệt bước cuối) | `WorkflowApprovedNotificationHandler` | `WorkflowApproved` | `startedByUserId` + người tạo/phụ trách hồ sơ (`OwnerUserIds`, `PaymentOwnerUserIds`) |
| `Workflow.Rejected` | `WorkflowDecisionService.DecideAsync` (`WorkflowAction.Reject`) | `WorkflowRejectedNotificationHandler` | `WorkflowRejected` | `startedByUserId` + người tạo/phụ trách hồ sơ (`OwnerUserIds`), kèm lý do từ chối |
| `Workflow.RevisionRequested` | `WorkflowDecisionService.DecideAsync` (`WorkflowAction.RequestRevision`) | `WorkflowRevisionRequestedNotificationHandler` | `WorkflowRevisionRequested` | `startedByUserId` + người tạo/phụ trách hồ sơ (`OwnerUserIds`), kèm yêu cầu chỉnh sửa |
| `ESign.SessionSigned` | `ESignService.ProcessWebhookAsync` (`Signed`) | `ESignSignedNotificationHandler` | `ESignSigned` | `initiatedByUserId` (người gửi ký) + Kế toán phụ trách (`PaymentOwnerUserIds`) + Chủ hợp đồng (`OwnerUserIds`) |
| `ESign.SessionFailed` | `ESignService.ProcessWebhookAsync` (`Failed`) | `ESignFailedNotificationHandler` | `ESignFailed` | `initiatedByUserId` + Kế toán phụ trách (`PaymentOwnerUserIds`, fallback `OwnerUserIds`), kèm `reason` |
| `ESign.SessionCancelled` | `ESignService.ProcessWebhookAsync` (`Cancelled`) | `ESignCancelledNotificationHandler` | `ESignCancelled` | `initiatedByUserId` + Kế toán phụ trách (`PaymentOwnerUserIds`, fallback `OwnerUserIds`), kèm `reason` |

### Chống trùng khi Outbox retry
- Mỗi sự kiện Outbox dùng `idempotencyKey` riêng lúc enqueue (`workflow-step-assigned:{instanceId}:{stepId}`, `workflow-outcome:{instanceId}:{status}`, `esign-outcome:{sessionId}:{webhookEventId}`).
- Khi handler tạo thông báo cho từng người nhận, hệ thống gắn `DeduplicationKey = "outbox:{outboxMessageId:N}:user:{recipientId:N}"`. Nếu Outbox worker retry lại cùng message sau sự cố tạm thời, không có thông báo trùng lặp nào được chèn thêm.

---

## 4. Background Job nhắc hợp đồng sắp hết hạn & cơ chế chống trùng

- **Service**: `ContractExpiryReminderService` (`src/Modules/Notification/Services/ContractExpiryReminderService.cs`).
- **Hosted Service**: `ContractExpiryReminderHostedService` (`BackgroundService`), đăng ký trong `NotificationModuleExtensions`.
- **Cấu hình tại `src/Api/appsettings.json`**:

```json
"Notification": {
  "ContractExpiryReminder": {
    "Enabled": true,
    "RunOnStartup": false,
    "CronExpression": "10 0 * * *",
    "BusinessTimezoneOffsetHours": 7,
    "PollIntervalSeconds": 60,
    "ThresholdDays": [ 30, 15, 7, 1 ]
  }
}
```

### Quy tắc chọn hợp đồng, mốc nhắc & chống gửi trùng
1. **Phạm vi hợp đồng**: Chỉ quét hợp đồng ở trạng thái `Active` hoặc `Approved` (đồng bộ với `CTR-05`) có `effectiveDate <= EffectiveTo <= effectiveDate + max(ThresholdDays)`.
2. **Người nhận**: Tập hợp loại trùng của `Contract.OwnerUserId`, `Contract.PaymentOwnerUserId`, và `Contract.CreatedBy`.
3. **Chiến lược khớp mốc nhắc (Threshold Bucket)**:
   - Sắp xếp tăng dần các mốc dương trong `ThresholdDays` (VD: `[1, 7, 15, 30]`).
   - Với `daysRemaining = EffectiveTo - effectiveDate` (`>= 0`), chọn mốc nhỏ nhất `milestone >= daysRemaining`.
   - Ví dụ: còn `25` ngày -> khớp mốc `30`; ngày hôm sau còn `24` ngày -> vẫn thuộc mốc `30` (không gửi lặp); đến khi còn `7` ngày (hoặc `6` ngày nếu hôm trước server bảo trì) -> bước sang mốc `7` và gửi đúng 1 lần cho mốc `7` (không bỏ sót).
4. **Cơ chế chống trùng 2 lớp (Idempotency / Deduplication)**:
   - Khóa chống trùng chuẩn:
     ```
     contract-expiry:{contractId:N}:{effectiveTo:yyyyMMdd}:d{milestone}:user:{userId:N}
     ```
   - **Lớp ứng dụng**: `NotificationService.CreateBatchAsync` kiểm tra các `DeduplicationKey` đã tồn tại trong DB theo lô trước khi chèn.
   - **Lớp cơ sở dữ liệu**: Unique Partial Index `uq_notifications_deduplication_key` trên PostgreSQL chặn mọi race condition đồng thời (bắt `PostgresErrorCodes.UniqueViolation` / `23505` và bỏ qua an toàn).
   - **Hỗ trợ gia hạn hợp đồng**: Vì khóa có chứa `effectiveTo:yyyyMMdd`, nếu hợp đồng sau đó được gia hạn sang ngày `EffectiveTo` mới (qua phụ lục hoặc gia hạn), các mốc nhắc sẽ tự động hoạt động lại cho chu kỳ hết hạn mới.

---

## 5. Contract REST API cho Frontend (TASK-103)

- **Base URL**: `/api/v1/notifications`
- **Xác thực**: Tất cả endpoint nghiệp vụ đều yêu cầu header `Authorization: Bearer <accessToken>` (`[Authorize]`). Backend luôn lấy `userId` từ JWT (`ClaimTypes.NameIdentifier` hoặc `sub`). Mọi yêu cầu truyền `?userId=...` sẽ bị từ chối với `400 Bad Request`.

### 5.1. Lấy danh sách thông báo có phân trang + `unreadCount`

- **Endpoint**: `GET /api/v1/notifications`
- **Query Parameters**:
  - `pageIndex` (`int`, mặc định `1`, tối thiểu `1`)
  - `pageSize` (`int`, mặc định `20`, giới hạn `1..100`)
  - `unreadOnly` (`bool?`, mặc định `null` — truyền `true` để chỉ lấy thông báo chưa đọc)
  - `type` (`string?`, tùy chọn — lọc theo giá trị `NotificationTypes`, VD: `WorkflowPending`, `ContractExpiring`, `ESignSigned`)
- **Sắp xếp**: Mới nhất trước (`createdAt DESC, id DESC`).
- **Response `200 OK`**:

```json
{
  "items": [
    {
      "id": "019421a0-1234-7000-8000-000000000001",
      "userId": "019318a0-0601-7000-8000-000000000600",
      "title": "Có hồ sơ mới cần phê duyệt: Hợp đồng HD-2026-001",
      "content": "Hợp đồng HD-2026-001 đang chờ bạn phê duyệt tại bước 1 (Trưởng phòng KD duyệt).",
      "type": "WorkflowPending",
      "entityType": "Contract",
      "entityId": "019421a0-0000-7000-8000-000000000099",
      "isRead": false,
      "readAt": null,
      "actionUrl": "/contracts/019421a0-0000-7000-8000-000000000099",
      "createdAt": "2026-04-10T09:00:00Z"
    }
  ],
  "pageIndex": 1,
  "pageSize": 20,
  "totalCount": 12,
  "totalPages": 1,
  "hasPreviousPage": false,
  "hasNextPage": false,
  "unreadCount": 4
}
```

> Lưu ý cho Frontend: `unreadCount` luôn là **tổng số thông báo chưa đọc toàn cục của user hiện tại** (không phụ thuộc vào `pageIndex`/`pageSize`/`type`), giúp cập nhật đồng bộ badge chuông ngay khi mở dropdown.

### 5.2. Đếm số thông báo chưa đọc (nhẹ cho polling badge chuông)

- **Endpoint**: `GET /api/v1/notifications/unread-count`
- **Response `200 OK`**:

```json
{
  "unreadCount": 4
}
```

### 5.3. Đánh dấu đã đọc 1 thông báo

- **Endpoint**: `PATCH /api/v1/notifications/{id}/read`
- **Quyền sở hữu**: Chỉ chủ sở hữu thông báo (`notification.userId == jwtUserId`) mới được thao tác.
- **Response `200 OK`** (idempotent — gọi lặp lại trên thông báo đã đọc vẫn trả `200 OK` và giữ nguyên `readAt` ban đầu):

```json
{
  "notification": {
    "id": "019421a0-1234-7000-8000-000000000001",
    "userId": "019318a0-0601-7000-8000-000000000600",
    "title": "Có hồ sơ mới cần phê duyệt: Hợp đồng HD-2026-001",
    "content": "Hợp đồng HD-2026-001 đang chờ bạn phê duyệt tại bước 1 (Trưởng phòng KD duyệt).",
    "type": "WorkflowPending",
    "entityType": "Contract",
    "entityId": "019421a0-0000-7000-8000-000000000099",
    "isRead": true,
    "readAt": "2026-04-10T09:15:30Z",
    "actionUrl": "/contracts/019421a0-0000-7000-8000-000000000099",
    "createdAt": "2026-04-10T09:00:00Z"
  },
  "unreadCount": 3
}
```

- **Mã lỗi**:
  - `401 Unauthorized`: Thiếu hoặc sai JWT.
  - `403 Forbidden`: Thông báo thuộc về người dùng khác.
  - `404 Not Found`: Không tìm thấy thông báo theo `id`.

### 5.4. Đánh dấu đã đọc tất cả thông báo của chính mình

- **Endpoint**: `PATCH /api/v1/notifications/read-all`
- **Response `200 OK`**:

```json
{
  "markedCount": 3,
  "unreadCount": 0
}
```

### 5.5. Bảng ánh xạ `type` & `actionUrl` cho Frontend (TASK-103)

| `type` | Nhóm UI / Icon gợi ý | `entityType` phổ biến | `actionUrl` mặc định |
|---|---|---|---|
| `WorkflowPending` | Chờ duyệt (warning/info) | `Contract`, `Addendum`, `PriceList`, `PaymentStatement` | `/contracts/{id}`, `/pricing/{id}`, `/payments/{id}` |
| `WorkflowApproved` | Duyệt hoàn tất (success) | `Contract`, `Addendum`, `PriceList`, `PaymentStatement` | Đường dẫn chi tiết hồ sơ |
| `WorkflowRejected` | Từ chối (danger) | `Contract`, `Addendum`, `PriceList`, `PaymentStatement` | Đường dẫn chi tiết hồ sơ |
| `WorkflowRevisionRequested` | Yêu cầu chỉnh sửa (warning) | `Contract`, `Addendum`, `PriceList`, `PaymentStatement` | Đường dẫn chi tiết hồ sơ |
| `ESignSigned` | Ký điện tử xong (success) | `PaymentStatement` | `/payments/{entityId}` |
| `ESignFailed` | Ký điện tử lỗi (danger) | `PaymentStatement` | `/payments/{entityId}` |
| `ESignCancelled` | Hủy phiên ký (neutral/warning) | `PaymentStatement` | `/payments/{entityId}` |
| `ContractExpiring` | Hợp đồng sắp hết hạn (warning) | `Contract` | `/contracts/{entityId}` |
| `System` | Thông báo hệ thống | `null` | `/workflow/inbox` |

---

## 6. Kết quả Build & Kiểm thử thực tế

### 6.1. Kết quả `dotnet build`
- Lệnh chạy: `dotnet build --no-restore --disable-build-servers -p:UseSharedCompilation=false -m:1` (sau khi `dotnet restore tests/UnitTests/Qtkd.UnitTests.csproj` do thêm tham chiếu `Qtkd.Modules.Notification` vào `Qtkd.UnitTests`).
- Kết quả: **Build succeeded — 0 Error(s)** (chỉ có 9 cảnh báo NuGet `NU1903` tiền tồn tại của gói `Microsoft.Bcl.Cryptography 10.0.2`).

### 6.2. Kết quả Unit Tests (`tests/UnitTests/Qtkd.UnitTests.csproj`)
- **Tổng số test chạy**: `529`
- **Passed**: `529` | **Failed**: `0` | **Skipped**: `0`
- Trong đó gồm **7 test mới cho TASK-102** (`tests/UnitTests/NotificationTask102UnitTests.cs`):
  1. `WorkflowSubmissionAndMultiStepApproval_ThroughOutbox_ShouldNotifyRightRecipientsAtEachStep`
  2. `WorkflowRejectedAndRevisionRequested_ThroughOutbox_ShouldNotifySubmitterWithReason`
  3. `ESignSignedWebhook_ThroughOutbox_ShouldNotifyPaymentAndContractOwnersWithoutDuplicatesOnReplay`
  4. `ESignFailedAndCancelled_ThroughOutbox_ShouldNotifyAccountantWithReason`
  5. `ContractExpiryReminder_ShouldMatchConfiguredThresholdsAndPreventDuplicates`
  6. `NotificationService_PaginationUnreadCountAndOwnershipGuard_ShouldWorkCorrectly`
  7. `NotificationDbContext_ShouldConfigureSchemaTableAndUniqueDeduplicationIndex`
- Toàn bộ bộ test hồi quy liên quan (`OutboxPatternTask99UnitTests`, `ESignTask96And97UnitTests`, `WorkflowSubmissionUnitTests`, `WorkflowDecisionUnitTests`, `WorkflowDecisionConcurrencyTask101UnitTests`, `ContractSprint2UnitTests`, ...) đều **PASSED 100%**.

### 6.3. Kết quả Integration Tests (`tests/IntegrationTests/Qtkd.IntegrationTests.csproj`)
- **TASK-102 API Integration Tests** (`--filter "Task=102"`, file `tests/IntegrationTests/Task102NotificationApiTests.cs`):
  - **Passed**: `3/3` | **Failed**: `0`
  - Gồm: kiểm tra `401 Unauthorized` & chặn `userId` query (`400`), luồng đầy đủ `GET /notifications` + `GET /unread-count` + `PATCH /{id}/read` (chặn `403` chéo user) + `PATCH /read-all`, và chạy `IContractExpiryReminderService` + xác nhận đăng ký `ContractExpiryReminderHostedService` chống trùng.
- **Kiểm tra hồi quy toàn bộ Integration Tests không dùng Testcontainers/PostgreSQL** (`--filter "Category!=Testcontainers&Database!=PostgreSQL&FullyQualifiedName!~DataSeederTests"`):
  - **Passed**: `167/169` | **Failed**: `2` (không phải lỗi do TASK-102).
  - **Ghi nhận thực tế 2 lỗi tiền tồn tại / môi trường ngoài phạm vi TASK-102**:
    1. `Sprint3HoangIntegrationTests.EndToEnd_Pricing_Periods_Cancel_Reconcile_Submit_ShouldSucceed` (line 159) và `Sprint3EndToEndFlowTests.FullUnifiedFlow_Accountant_PricingWorkflow_Production_Period_Payment_ShouldSucceed` (line 162): đều thất bại ở bước `POST /api/v1/production/records` (`Expected: Created, Actual: Conflict`) do các test Sprint 3 này gán cứng ngày năm `2026` trong khi đồng hồ hệ thống hiện tại đang là `2027-01-02`.
    2. `DataSeederTests` và các test gắn trait `Testcontainers` / `Database=PostgreSQL` chưa chạy trong phiên kiểm thử sandbox không có dịch vụ PostgreSQL/Docker cục bộ; migration PostgreSQL `20261230090000_InitialNotificationSchema` đã được kiểm chứng cấu trúc schema/table/index qua unit test và tuân thủ đúng chuẩn của `ESign` & `Outbox` (bộ test PostgreSQL chuyên sâu sẽ hoàn thiện tiếp ở **TASK-104**).
