# Hướng dẫn Outbox Pattern & Sự kiện tích hợp (TASK-99)

Tài liệu này mô tả thiết kế bảng `outbox.outbox_messages`, cơ chế Background Worker retry (exponential backoff), danh sách các `event_type` đang được phát hành, và hướng dẫn cụ thể cho phân hệ **Thông báo (`TASK-102`)** hoặc các module tích hợp khác đăng ký lắng nghe sự kiện.

---

## 1. Kiến trúc tổng quan (`APR-07`)

Mã nguồn nằm tại `src/BuildingBlocks/Outbox/`:
- Entity & Options: [OutboxMessage.cs](file:///d:/QTKD_Project/src/BuildingBlocks/Outbox/OutboxMessage.cs)
- DbContext: [OutboxDbContext.cs](file:///d:/QTKD_Project/src/BuildingBlocks/Outbox/OutboxDbContext.cs)
- Migration: [20261229090000_InitialOutboxSchema.cs](file:///d:/QTKD_Project/src/BuildingBlocks/Outbox/Migrations/20261229090000_InitialOutboxSchema.cs)
- Publisher, Processor & HostedService: [OutboxServices.cs](file:///d:/QTKD_Project/src/BuildingBlocks/Outbox/OutboxServices.cs)

### Luồng xử lý:
1. Nghiệp vụ gọi `IOutboxPublisher.EnqueueAsync(...)` để ghi bản ghi `OutboxMessage` (`status = 'Pending'`) vào bảng `outbox.outbox_messages`.
   - Nếu có `idempotencyKey`, hệ thống kiểm tra trùng lặp và có **Unique Partial Index** trên `outbox.outbox_messages(idempotency_key)` để đảm bảo không tạo sự kiện trùng.
2. `OutboxProcessorHostedService` (`BackgroundService`) chạy định kỳ (mặc định mỗi `5 giây`), gọi `OutboxProcessor.ProcessDueMessagesAsync()`.
3. Với mỗi bản ghi đủ điều kiện (`status IN ('Pending', 'Failed', 'Processing')` và `next_retry_at IS NULL OR next_retry_at <= NOW()`):
   - Đánh dấu `Processing` trước khi gọi handler (nếu tiến trình crash đột ngột giữa chừng, `next_retry_at <= NOW()` nên lần khởi động lại vẫn nhặt lên xử lý tiếp, không mất sự kiện).
   - Phân phối tới **tất cả** `IOutboxEventHandler` đã đăng ký khớp `EventType`.
   - Nếu mọi handler thành công → chuyển sang `Processed`, gán `processed_at`, xóa `next_retry_at` và `last_error`.
   - Nếu có handler ném ngoại lệ (ví dụ nhà cung cấp E-Sign hoặc SMTP/Notification tạm thời sập):
     - Tăng `retry_count += 1`, lưu `last_error`.
     - Nếu `retry_count >= max_retries` (mặc định `5`) → chuyển `DeadLettered` (không retry vô hạn, giữ lại để Admin tra cứu).
     - Ngược lại → chuyển `Failed` và đặt lịch retry tiếp theo theo **Exponential Backoff**:
       $$\text{delay} = \min\big(1800,\ \text{BaseRetryDelaySeconds} \times 2^{\text{retryCount} - 1}\big)\ \text{giây}$$

---

## 2. Cấu trúc bảng `outbox.outbox_messages`

| Cột | Kiểu dữ liệu | Ý nghĩa |
|---|---|---|
| `id` | `uuid` (PK) | Khóa chính bản ghi outbox |
| `event_type` | `varchar(150)` | Tên sự kiện (xem mục 3) |
| `aggregate_id` | `uuid` (nullable) | ID đối tượng gốc (VD: `sessionId` hoặc `paymentStatementId`) |
| `payload` | `jsonb` | Nội dung JSON của sự kiện |
| `idempotency_key` | `varchar(200)` (nullable, unique partial) | Khóa chống ghi trùng sự kiện |
| `status` | `varchar(30)` | `'Pending'`, `'Processing'`, `'Processed'`, `'Failed'`, `'DeadLettered'` |
| `retry_count` | `int` | Số lần đã thử lại |
| `max_retries` | `int` | Số lần thử tối đa (mặc định `5`) |
| `next_retry_at` | `timestamptz` (nullable) | Thời điểm sớm nhất được phép xử lý lại |
| `processed_at` | `timestamptz` (nullable) | Thời điểm xử lý thành công |
| `last_error` | `varchar(2000)` (nullable) | Thông điệp lỗi gần nhất |
| `created_at` / `updated_at` | `timestamptz` | Thời điểm tạo / cập nhật |

### Cấu hình trong `appsettings.json` (`OutboxOptions`):
```json
"Outbox": {
  "Enabled": true,
  "PollingIntervalSeconds": 5,
  "BatchSize": 20,
  "BaseRetryDelaySeconds": 10,
  "MaxRetries": 5
}
```

---

## 3. Danh sách `event_type` hiện có (`OutboxEventTypes`)

Định nghĩa tại `Qtkd.BuildingBlocks.Outbox.OutboxEventTypes`:

| Constant | `event_type` string | Nguồn phát | Payload JSON thực tế |
|---|---|---|---|
| `ESignSessionRequested` | `ESign.SessionRequested` | `ESignService` (khi provider lỗi tạm thời lúc gửi/retry) | `{ "sessionId": "uuid", "documentId": "uuid", "documentCode": "TT-..." }` |
| `ESignSessionSigned` | `ESign.SessionSigned` | `ESignService.ProcessWebhookAsync` (`Signed`) | `{ "sessionId": "uuid", "documentId": "uuid", "documentType": "PaymentStatement", "documentCode": "TT-...", "status": "Signed", "signedAt": "ISO-8601", "reason": null, "webhookEventId": "..." }` |
| `ESignSessionFailed` | `ESign.SessionFailed` | `ESignService.ProcessWebhookAsync` (`Failed`) | `{ "sessionId": "uuid", "documentId": "uuid", "documentType": "PaymentStatement", "documentCode": "TT-...", "status": "Failed", "signedAt": null, "reason": "...", "webhookEventId": "..." }` |
| `ESignSessionCancelled` | `ESign.SessionCancelled` | `ESignService.ProcessWebhookAsync` (`Cancelled`) | `{ "sessionId": "uuid", "documentId": "uuid", "documentType": "PaymentStatement", "documentCode": "TT-...", "status": "Cancelled", "signedAt": null, "reason": "...", "webhookEventId": "..." }` |

---

## 4. Hướng dẫn đăng ký Consumer (cho `TASK-102` Notification)

Module **Notification** chỉ cần tạo class implement `IOutboxEventHandler` và đăng ký DI bằng `AddScoped<IOutboxEventHandler, ...>()` trong `NotificationModuleExtensions.cs`:

```csharp
using System.Text.Json;
using Qtkd.BuildingBlocks.Outbox;

public sealed class ESignSignedNotificationHandler : IOutboxEventHandler
{
    public string EventType => OutboxEventTypes.ESignSessionSigned;

    public async Task HandleAsync(OutboxMessage message, CancellationToken ct = default)
    {
        using var doc = JsonDocument.Parse(message.Payload);
        var documentId = doc.RootElement.GetProperty("documentId").GetGuid();
        var documentCode = doc.RootElement.GetProperty("documentCode").GetString();

        // Tạo bản ghi thông báo in-app cho Kế toán phụ trách / người tạo hồ sơ
        // Lưu ý: nên dùng message.Id làm khóa chống trùng khi retry!
        await Task.CompletedTask;
    }
}
```

Đăng ký trong `AddNotificationModule`:
```csharp
services.AddScoped<IOutboxEventHandler, ESignSignedNotificationHandler>();
```

> **Lưu ý quan trọng**:
> - Nhiều module có thể cùng đăng ký `IOutboxEventHandler` cho cùng một `EventType`; `OutboxProcessor` sẽ gọi lần lượt tất cả các handler khớp `EventType`.
> - Nếu một `EventType` tạm thời chưa có handler nào (ví dụ `ESign.SessionSigned` trước khi `TASK-102` merge vào), `OutboxProcessor` sẽ đánh dấu bản ghi là `Processed` (no-op an toàn) thay vì kẹt vô hạn.
> - Nếu module Workflow/Approval (`TASK-102`) muốn phát thêm sự kiện duyệt/từ chối qua Outbox, chỉ cần inject `IOutboxPublisher` và gọi `EnqueueAsync("Workflow.StepAssigned", payload, aggregateId, idempotencyKey)`.

---

## 5. Kịch bản kiểm thử chịu lỗi (cho `TASK-99` & Demo `TASK-114`)

Hệ thống đã có sẵn bộ test tự động chứng minh **không mất sự kiện & không xử lý trùng**:
- Unit tests: [OutboxPatternTask99UnitTests.cs](file:///d:/QTKD_Project/tests/UnitTests/OutboxPatternTask99UnitTests.cs)
- PostgreSQL 16 Integration tests: [ESignAndOutboxTask96To99PostgresTests.cs](file:///d:/QTKD_Project/tests/IntegrationTests/ESignAndOutboxTask96To99PostgresTests.cs)
  - Kịch bản: Bật `SimulatedESignProvider.IsTemporarilyUnavailable = true` (mô phỏng dịch vụ E-Sign bị sập) → gửi ký tạo phiên `Pending` + ghi `outbox_messages` (`ESign.SessionRequested`) → worker chạy lúc đang sập tăng `retry_count = 1`, đặt `status = 'Failed'` với `next_retry_at > now` → phục hồi dịch vụ (`IsTemporarilyUnavailable = false`) → worker chạy đợt retry tiếp theo → `outbox_messages` chuyển `Processed`, phiên ký chuyển `Signing` với đúng 1 `provider_session_id` duy nhất, không mất dữ liệu và không tạo trùng.
