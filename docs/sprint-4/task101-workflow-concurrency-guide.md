# TASK-101 (PB-33 - Sprint 4): Chống duyệt đồng thời (Race Condition) & Kiểm thử đa luồng Workflow

## 1. Mục tiêu nghiệp vụ

Ngăn chặn tuyệt đối hiện tượng **Race Condition (duyệt đồng thời)** khi hai hoặc nhiều yêu cầu phê duyệt (`approve`, `reject`, `request-revision`) gửi song song vào cùng một bước duyệt (`WorkflowStepInstance`):

- **Đúng 1 yêu cầu thành công (`200 OK`)**, mọi yêu cầu xung đột còn lại nhận **HTTP `409 Conflict`** theo chuẩn RFC 7807 (`application/problem+json`) kèm thông báo tiếng Việt rõ ràng.
- Không hoàn thành bước duyệt 2 lần, không sinh lịch sử duyệt (`workflow_history`) trùng lặp, không kích hoạt trùng bước `Pending` hoặc nhảy sai bước.
- Giữ nguyên tính nguyên tử của transaction trong `WorkflowDecisionUnitOfWork` và tương thích hoàn toàn với đồng bộ trạng thái hồ sơ, **Outbox Pattern** và **Audit Trail** trên nhánh hiện tại.
- Tương thích ngược 100% với Frontend hiện có (không bắt buộc thay đổi payload gọi API).

---

## 2. Cơ chế Concurrency & Locking (Phòng thủ đa lớp)

Hệ thống kết hợp **4 lớp bảo vệ đồng thời** trong luồng `POST /api/v1/workflow/{id}/{approve|reject|request-revision}`:

### Lớp 1: Khóa hàng mức Transaction trên PostgreSQL (`FOR UPDATE NOWAIT`)

Trong `WorkflowDecisionService.LockWorkflowForDecisionAsync` (chạy bên trong transaction của `WorkflowDecisionUnitOfWork`):

```sql
SELECT 1 FROM public.workflow_instances WHERE id = @instanceId FOR UPDATE NOWAIT;
SELECT 1 FROM public.workflow_step_instances WHERE instance_id = @instanceId ORDER BY step_order FOR UPDATE NOWAIT;
```

- **Thứ tự khóa cố định (parent -> child, tăng dần theo `step_order`)**: Loại trừ hoàn toàn khả năng tạo chu trình chờ khóa (deadlock) giữa các yêu cầu `approve` và `reject`/`request-revision` song song.
- **`FOR UPDATE NOWAIT`**: Khi request thứ nhất đang giữ khóa trong transaction, request thứ hai không bị treo chờ luồng mà nhận ngay mã lỗi PostgreSQL `55P03` (`LockNotAvailable`), rollback sạch transaction và chuyển thành **`ConflictException` (`409 Conflict`)**.
- **Chống torn read**: Việc khóa diễn ra **trước** truy vấn `AsSplitQuery()` nạp `WorkflowInstance` + `Steps`, đảm bảo toàn bộ kiểm tra trạng thái nghiệp vụ luôn đọc trên snapshot nhất quán.

### Lớp 2: Optimistic Concurrency với `xmin` / `RowVersion`

- `WorkflowInstance` và `WorkflowStepInstance` kế thừa `BaseEntity.RowVersion` (`uint`), được cấu hình rõ `.Property(x => x.RowVersion).IsRowVersion()` trong cả `WorkflowInstanceConfiguration`, `WorkflowStepInstanceConfiguration` và `ModuleDbContext`, ánh xạ trực tiếp tới cột hệ thống `xmin` của PostgreSQL (không tạo cột vật lý, không sinh pending migration).
- Trước khi `SaveChangesAsync`, `WorkflowDecisionService` cập nhật cả `current` (`Status`, `ActedByUserId`, `ActedAt`, `Comment`, `UpdatedBy`, `UpdatedAt`) và `instance` (`UpdatedBy`, `UpdatedAt`, `Status`/`CurrentStepOrder`). EF Core tự động sinh câu lệnh kèm điều kiện phiên bản:
  ```sql
  UPDATE public.workflow_instances SET ... WHERE id = @p0 AND xmin = @p1 RETURNING xmin;
  UPDATE public.workflow_step_instances SET ... WHERE id = @p2 AND xmin = @p3 RETURNING xmin;
  ```
- Bổ sung trường tùy chọn `expectedRowVersion` (`uint?`) trên `WorkflowDecisionRequest`:
  - Nếu client không gửi (`null`): giữ nguyên hành vi cũ, dựa trên khóa `FOR UPDATE NOWAIT` + `xmin` tự động của EF Core.
  - Nếu client gửi `expectedRowVersion` và khác với `current.RowVersion` hiện tại trong CSDL: trả ngay `409 Conflict` trước khi ghi.
- Nếu `DbUpdateConcurrencyException` phát sinh khi lưu (do `xmin` bị thay đổi từ bất kỳ nguồn nào khác), `WorkflowDecisionService` bắt và chuyển thành `ConflictException` (`409 Conflict`) đồng thời rollback toàn bộ transaction.

### Lớp 3: Phân quyền ngữ cảnh an toàn cho request song song (`WorkflowStepAssigneeHandler`)

- **Vấn đề đã xử lý**: Khi bước 1 (giao cho User A) vừa được request #1 duyệt xong và bước 2 lập tức chuyển sang User B (`Pending`), request #2 của User A (gửi song song cùng `stepInstanceId` của bước 1) nếu chỉ kiểm tra theo `currentPendingStep` (bước 2 của User B) sẽ bị trả nhầm `403 Forbidden` thay vì `409 Conflict`.
- **Giải pháp**: `WorkflowStepAssigneeHandler` bật `EnableBuffering()`, đọc trước `stepInstanceId` từ JSON body (và tua lại `Body.Position = 0` trong `finally`). Nếu `stepInstanceId` thuộc quy trình hiện tại và đúng là bước đã giao cho `actorId`, handler cho đi tiếp vào `WorkflowDecisionService` để trả đúng **`409 Conflict` (APR-02)**. Nếu `actorId` gửi yêu cầu lên bước giao cho người khác (ví dụ User A thử duyệt bước 2 của User B), handler vẫn chặn **`403 Forbidden` (APR-01)**.

### Lớp 4: Ràng buộc CSDL & Transaction nguyên tử (`WorkflowDecisionUnitOfWork`)

- Partial unique indexes trên PostgreSQL:
  - `uq_workflow_step_instances_instance_pending` (`status = 'Pending'`) đảm bảo tối đa 1 bước `Pending` trên mỗi `workflow_instance`.
  - `uq_workflow_instances_entity_running` (`status = 'Running'`) đảm bảo tối đa 1 quy trình đang chạy cho mỗi hồ sơ.
- Toàn bộ cập nhật Workflow (`workflow_instances`, `workflow_step_instances`, `workflow_history`) và đồng bộ trạng thái hồ sơ nghiệp vụ (Contracts/Addendum/PriceList/Payments, Outbox, Audit) dùng chung 1 transaction PostgreSQL trong `WorkflowDecisionUnitOfWork`. Mọi lỗi hoặc xung đột đều rollback toàn phần và dọn `ChangeTracker`.

---

## 3. Quy chuẩn phản hồi HTTP `409 Conflict`

`WorkflowController` khai báo `[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]` trên cả 3 endpoint quyết định (`/approve`, `/reject`, `/request-revision`). `GlobalExceptionHandler` chuyển `ConflictException` thành RFC 7807 `ProblemDetails`:

### Ví dụ response `409 Conflict` (`application/problem+json`)

```json
{
  "type": "https://httpstatuses.com/409",
  "title": "Xung đột dữ liệu / Concurrency Conflict",
  "status": 409,
  "detail": "Bước duyệt đang được xử lý đồng thời bởi yêu cầu khác. Vui lòng tải lại hồ sơ trước khi thao tác.",
  "instance": "/api/v1/workflow/0195f000-0000-7000-8000-000000000001/approve",
  "traceId": "00-...",
  "timestamp": "2027-01-02T08:38:49.1234567+00:00"
}
```

### Bảng ánh xạ tình huống xung đột -> HTTP `409 Conflict`

| Tình huống phát sinh | Ngoại lệ gốc / Điều kiện | Thông báo `detail` trả về |
|---|---|---|
| Có request khác đang giữ khóa hàng `FOR UPDATE NOWAIT` | `PostgresException` (`55P03` - `LockNotAvailable`) | `Bước duyệt đang được xử lý đồng thời bởi yêu cầu khác. Vui lòng tải lại hồ sơ trước khi thao tác.` |
| Bước đã hoàn tất/chuyển lượt bởi request thắng trước đó | `instance.Status != Running` / `current.Status != Pending` / `ActedAt != null` | `Bước không còn chờ bạn xử lý, đã được xử lý hoặc chưa đến lượt (APR-02). Hãy tải lại hồ sơ.` |
| `xmin` / `RowVersion` thay đổi khi `SaveChangesAsync` | `DbUpdateConcurrencyException` | `Bước duyệt đã được xử lý hoặc dữ liệu đã thay đổi bởi yêu cầu khác (xung đột phiên bản). Vui lòng tải lại hồ sơ trước khi thao tác.` |
| Client gửi `expectedRowVersion` cũ | `current.RowVersion != request.ExpectedRowVersion` | `Dữ liệu bước duyệt đã thay đổi bởi yêu cầu khác (xung đột phiên bản RowVersion/xmin). Hãy tải lại hồ sơ trước khi thao tác.` |
| Deadlock / Serialization failure | `PostgresException` (`40P01` / `40001`) | `Xung đột xử lý đồng thời trên bước duyệt. Vui lòng tải lại hồ sơ và kiểm tra trạng thái mới nhất.` |
| Vi phạm ràng buộc duy nhất / khóa ngoại đồng thời | `DbUpdateException` (`23505` / `23503`) | `Dữ liệu workflow hoặc người duyệt đã thay đổi đồng thời. Vui lòng tải lại hồ sơ.` |

---

## 4. Phạm vi file đã triển khai

### Mã nguồn Backend (Module Workflow)
- `src/Modules/Workflow/Services/WorkflowDecisionService.cs`: Bổ sung `LockWorkflowForDecisionAsync` (`FOR UPDATE NOWAIT`), kiểm tra `ExpectedRowVersion`, cập nhật `UpdatedAt` đồng bộ cho `xmin`, bắt đầy đủ `DbUpdateConcurrencyException` & `PostgresException` (`55P03`, `40P01`, `40001`, `23505`, `23503`).
- `src/Modules/Workflow/Persistence/Configurations/WorkflowInstanceConfiguration.cs`: Khai báo tường minh `RowVersion.IsRowVersion()`.
- `src/Modules/Workflow/Persistence/Configurations/WorkflowStepInstanceConfiguration.cs`: Khai báo tường minh `RowVersion.IsRowVersion()`.
- `src/Modules/Workflow/DTOs/WorkflowDecisionDtos.cs`: Thêm trường tùy chọn `ExpectedRowVersion` (`uint?`).
- `src/Modules/Workflow/Controllers/WorkflowController.cs`: Bổ sung metadata `ProducesResponseType(409)` cho 3 endpoint duyệt.
- `src/Modules/Workflow/Authorization/WorkflowStepAssigneeAuthorization.cs`: Kiểm tra `stepInstanceId` trong body (buffered) để request duyệt song song trên bước vừa chuyển người vẫn nhận `409 Conflict` thay vì `403 Forbidden`, giữ nguyên APR-01.

### Kiểm thử
- `tests/UnitTests/WorkflowDecisionConcurrencyTask101UnitTests.cs`: Bộ unit test mới cho TASK-101 (`ExpectedRowVersion`, `DbUpdateConcurrencyException`, 5 mã lỗi `PostgresException`, chạy song song qua `Barrier(2)` với 2 chế độ khóa, và `WorkflowStepAssigneeHandler` khi replay bước vừa hoàn thành).
- `tests/IntegrationTests/WorkflowDecisionConcurrencyTask101PostgresTests.cs`: Bộ integration test đa luồng trên PostgreSQL thật cho TASK-101:
  1. 2 request `approve` song song qua `Barrier(2)` trên bước giữa (người duyệt bước kế khác nhau) -> 1 `200 OK`, 1 `409 Conflict` (không bị `403`).
  2. 2 request `approve` song song qua `TaskCompletionSource` trên bước cuối -> hoàn tất hợp đồng đúng 1 lần, request còn lại `409 Conflict`.
  3. 2 request trái chiều `approve` vs `request-revision` song song qua `Barrier(2)` -> 1 `200 OK`, 1 `409 Conflict`, trạng thái Workflow & Contract nhất quán.
  4. Khóa hàng trực tiếp `SELECT 1 FROM public.workflow_instances ... FOR UPDATE` trên PostgreSQL thật -> chứng minh tức thời `FOR UPDATE NOWAIT` trả `409 Conflict`, sau khi mở khóa duyệt lại thành công `200 OK`.
  5. Kiểm chứng `xmin`/`RowVersion` trực tiếp giữa 2 `WorkflowDbContext` (`DbUpdateConcurrencyException`) và kiểm chứng `expectedRowVersion` qua HTTP (`409` khi cũ, `200` khi khớp).
  6. Burst 5 luồng song song qua `Barrier(5)` khi cùng người duyệt ở bước kế -> đúng 1 `200 OK`, 4 `409 Conflict`, chỉ tiến lên bước 2 đúng 1 lần, `workflow_history` có đúng 1 bản ghi.
- `tests/IntegrationTests/WorkflowDecisionPostgresTests.cs`: Cập nhật 2 test đồng thời cũ (`ConcurrentApproveAndReject`, `ConcurrentApprovals_SameActorOnNextStep`) từ barrier sau-lock `SynchronizeNextWrites(2)` sang phát song song qua `TaskCompletionSource` để tương thích với cơ chế khóa `FOR UPDATE NOWAIT` trước khi ghi.

---

## 5. Kết quả build và kiểm thử thực tế

Môi trường chạy: `.NET 10`, PostgreSQL thật qua `TASK43_POSTGRES_CONNECTION="Host=localhost;Port=5432;Database=postgres;Username=postgres;Password=postgres"` (fixture tự tạo và xóa database cô lập `qtkd_task43_test_*`).

| Hạng mục kiểm thử | Lệnh / Bộ test | Kết quả thực tế |
|---|---|---|
| Build toàn giải pháp | `dotnet build QtkdSolution.sln --no-restore -m:1 -nr:false` | **Thành công** (0 lỗi; 9 cảnh báo NuGet `NU1903` có sẵn trên nhánh) |
| Unit tests TASK-101 | `WorkflowDecisionConcurrencyTask101UnitTests` | **11/11 Passed** (0 Failed, 0 Skipped) |
| Toàn bộ Unit tests Workflow | `--filter "FullyQualifiedName~Workflow"` | **144/144 Passed** (0 Failed, 0 Skipped) |
| Integration tests Workflow API & Schema (InMemory) | `WorkflowDecisionApiTests`, `WorkflowContextAuthorizationTask55Tests`, `WorkflowSchemaTests`, `WorkflowSubmissionApiTests`, `WorkflowInboxApiTests`, `WorkflowConfigurationApiTests` | **85/85 Passed** (0 Failed, 0 Skipped) |
| PostgreSQL Integration tests TASK-101 | `WorkflowDecisionConcurrencyTask101PostgresTests` | **6/6 Passed** (0 Failed, 0 Skipped) |
| Regression Workflow trên PostgreSQL thật | `WorkflowDecisionPostgresTests` + `WorkflowDecisionConcurrencyTask101PostgresTests` + `WorkflowSubmissionPostgresTests` + `WorkflowConfigurationPostgresTests` + `WorkflowInboxPostgresTests` | **40 Passed, 1 Failed (lỗi pre-existing ngoài phạm vi TASK-101)** |

> **Ghi chú lỗi pre-existing đã ghi nhận minh bạch:**
> - Test `WorkflowDecisionPostgresTests.MigrationUpgradesExistingPendingData_AndPermitsCancelledWithoutLosingRows` thất bại với lỗi `42P01: relation "public.units_of_measure" does not exist` tại `QtkdDataSeeder.SeedPricingCatalogAsync`. Nguyên nhân: test migration từ Sprint 2 chỉ migrate đến `20261202124823_HardenWorkflowSchemaConstraints` (trước khi Sprint 3 bổ sung bảng `units_of_measure`) nhưng lại gọi `QtkdDataSeeder.SeedAsync` của nhánh hiện tại. Lỗi này không liên quan đến TASK-101 và được giữ nguyên để không đụng phần của các TASK khác.
> - Bộ `PriceListWorkflowTask75PostgresTests` (6 test) được skip khi chỉ đặt `TASK43_POSTGRES_CONNECTION` do sử dụng biến môi trường kích hoạt riêng của TASK-75.

---

## 6. Lệnh chạy lại kiểm thử cục bộ (PowerShell)

```powershell
# 1. Build giải pháp
dotnet build QtkdSolution.sln --no-restore

# 2. Chạy toàn bộ Unit Tests Workflow (bao gồm TASK-101)
dotnet test tests\UnitTests\Qtkd.UnitTests.csproj --no-build --filter "FullyQualifiedName~Workflow"

# 3. Chạy Integration Tests Workflow API & Schema (InMemory)
dotnet test tests\IntegrationTests\Qtkd.IntegrationTests.csproj --no-build --filter "FullyQualifiedName~WorkflowDecisionApiTests|FullyQualifiedName~WorkflowContextAuthorizationTask55Tests|FullyQualifiedName~WorkflowSchemaTests|FullyQualifiedName~WorkflowSubmissionApiTests|FullyQualifiedName~WorkflowInboxApiTests|FullyQualifiedName~WorkflowConfigurationApiTests"

# 4. Chạy Integration Tests đa luồng TASK-101 trên PostgreSQL thật
$env:TASK43_POSTGRES_CONNECTION = "Host=localhost;Port=5432;Database=postgres;Username=postgres;Password=postgres"
dotnet test tests\IntegrationTests\Qtkd.IntegrationTests.csproj --no-build --filter "FullyQualifiedName~WorkflowDecisionConcurrencyTask101PostgresTests"

# 5. Chạy Regression Workflow trên PostgreSQL thật
dotnet test tests\IntegrationTests\Qtkd.IntegrationTests.csproj --no-build --filter "FullyQualifiedName~WorkflowDecisionPostgresTests|FullyQualifiedName~WorkflowDecisionConcurrencyTask101PostgresTests|FullyQualifiedName~WorkflowSubmissionPostgresTests|FullyQualifiedName~WorkflowConfigurationPostgresTests|FullyQualifiedName~WorkflowInboxPostgresTests"
```
