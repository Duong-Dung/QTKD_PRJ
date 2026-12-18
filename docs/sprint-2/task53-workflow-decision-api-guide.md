# Hướng dẫn bàn giao TASK-53 — API xử lý duyệt

> **Sprint:** 02 · **Người thực hiện:** Huy  
> **Nhánh:** `feature/huy-task-46-51-53` · **Cập nhật:** 03/12/2026  
> **Tích hợp tiếp:** TASK-55 (phân quyền), TASK-56 (giao diện), TASK-58 (kiểm thử).

## 1. Phạm vi và phụ thuộc

TASK-53 triển khai ba thao tác: phê duyệt, từ chối và yêu cầu chỉnh sửa. Đã đối chiếu mô tả/tiêu chí TASK-53 trong bản Excel Sprint Backlog được cung cấp và [đặc tả nghiệp vụ Sprint 2](./sprint2-approval-and-ui-spec.md). File PDF Sprint Backlog trong repository chỉ chứa Sprint 1, không dùng để suy diễn TASK-53.

Các quy tắc APR-01 đến APR-04: đúng người được giao; không nhảy/lặp bước; từ chối/chỉnh sửa phải có lý do; từ chối kết thúc hồ sơ, yêu cầu chỉnh sửa cho phép sửa rồi gửi lại.

Tái sử dụng:

- TASK-41/42: Workflow entities, cấu hình EF, dữ liệu seed và ràng buộc database.
- [TASK-46](./task46-workflow-submission-api-guide.md): instance, bước và phiên bản định nghĩa được chốt khi gửi duyệt. Route gửi hợp đồng thực tế thuộc TASK-47: `POST /api/v1/contracts/{id}/submit`.
- TASK-67: `IWorkflowAssigneeResolver`, chọn lại người khi kích hoạt bước tiếp theo; không viết lại thuật toán chọn người.
- [TASK-51](./task51-workflow-inbox-api-guide.md): inbox cung cấp đúng ID instance và bước để thao tác.
- TASK-54: `IContractStatusSyncService`/`ContractStatusSyncService` cập nhật trạng thái nghiệp vụ Contract/Addendum; không sao chép state machine.

Không triển khai giao diện TASK-52/56, authorization handler dùng chung TASK-55, notification hoặc outbox. Chỉ hỗ trợ xử lý duyệt **Contract và Addendum**; PriceList/PaymentStatement trả 422 trước khi ghi vì chưa có adapter đồng bộ kết quả nghiệp vụ.

## 2. Endpoint và quyền truy cập

| Method/route | Hành động |
|---|---|
| `POST /api/v1/workflow/{id}/approve` | Duyệt bước hiện tại |
| `POST /api/v1/workflow/{id}/reject` | Từ chối, kết thúc workflow |
| `POST /api/v1/workflow/{id}/request-revision` | Yêu cầu chỉnh sửa, kết thúc lần gửi hiện tại |

`id` là **WorkflowInstanceId**, không phải ContractId hay DefinitionId. Cả ba route yêu cầu `Authorization: Bearer <access_token>`.

Actor lấy từ `NameIdentifier`/`sub` trong JWT; phải là GUID khác rỗng, tài khoản còn tồn tại và hoạt động. Backend kiểm tra `AssigneeUserId` đúng người đăng nhập, instance `Running`, step `Pending`, đúng `CurrentStepOrder` và chưa có thông tin đã xử lý. ADMIN không được duyệt hộ. Việc đã nhìn thấy inbox trước đó không thay thế kiểm tra quyền/trạng thái tại thời điểm POST.

DTO không nhận `actorId`, `userId`, assignee hay trạng thái do client quyết định. JSON có trường không được khai báo bị từ chối 400.

## 3. Request và response

`WorkflowDecisionRequest` dùng chung ba route:

| Trường JSON | Kiểu | Quy tắc |
|---|---|---|
| `stepInstanceId` | UUID | Bắt buộc, khác rỗng, thuộc đúng instance |
| `comment` | string/null | Tối đa 1000 ký tự; trim trước lưu; approve có thể bỏ qua, reject/revision bắt buộc có nội dung |

Ví dụ minh họa đúng DTO; UUID và thời gian dưới đây không phải dữ liệu môi trường của nhóm:

```http
POST /api/v1/workflow/019b0000-5300-7000-8000-000000000001/approve
Authorization: Bearer <access_token>
Content-Type: application/json

{
  "stepInstanceId": "019b0000-5300-7000-8000-000000000002",
  "comment": "Đã kiểm tra nội dung và hồ sơ kèm theo."
}
```

HTTP 200, `WorkflowDecisionResultDto`, ví dụ duyệt xong bước 1 và kích hoạt bước 2:

```json
{
  "workflowInstanceId": "019b0000-5300-7000-8000-000000000001",
  "stepInstanceId": "019b0000-5300-7000-8000-000000000002",
  "historyId": "019b0000-5300-7000-8000-000000000003",
  "action": "Approve",
  "stepStatus": "Approved",
  "workflowStatus": "Running",
  "currentStepOrder": 2,
  "currentStepInstanceId": "019b0000-5300-7000-8000-000000000004",
  "currentAssigneeUserId": "019b0000-5300-7000-8000-000000000005",
  "actedAt": "2026-12-03T10:00:00+00:00",
  "completedAt": null,
  "cancelledStepInstanceIds": []
}
```

Request từ chối hoặc yêu cầu chỉnh sửa dùng cùng cấu trúc, đổi route và nhập lý do, ví dụ `{"stepInstanceId":"019b0000-5300-7000-8000-000000000002","comment":"Bổ sung phụ lục và điều khoản thanh toán."}`.

Khi kết thúc: `workflowStatus` tương ứng `Approved`, `Rejected` hoặc `RevisionRequested`; `action` tương ứng `Approve`, `Reject` hoặc `RequestRevision`; `stepStatus` tương ứng `Approved`, `Rejected` hoặc `RevisionRequested`. `completedAt` có giá trị; cả ba trường `currentStepOrder`, `currentStepInstanceId`, `currentAssigneeUserId` là null. `cancelledStepInstanceIds` chứa ID các bước còn lại bị hủy, hoặc mảng rỗng khi không có. Cột `CurrentStepOrder` trong DB vẫn giữ số bước cuối đang xử lý để tuân thủ CHECK >= 1; client dùng response để biết không còn bước hiện tại.

## 4. Chuyển trạng thái, history và versioning

- Approve trung gian: bước hiện tại → Approved; bước kế tiếp Waiting → Pending; instance vẫn Running; Contract/Addendum vẫn UnderReview.
- Người bước kế tiếp được TASK-67 giải lại từ **định nghĩa thuộc phiên bản instance**, kể cả trước đó đã được dự kiến người duyệt khi submit. Tải pending counts và trừ bước hiện tại khỏi tải của actor trước khi chọn. Không tìm được người hợp lệ: 422, giữ nguyên bước đang chờ và không ghi history.
- Approve cuối: instance → Approved, đặt CompletedAt, gọi TASK-54 cập nhật hồ sơ → Approved.
- Reject: instance/hồ sơ → Rejected; các bước sau → Cancelled. Đây là kết quả cuối của lần gửi; submit lại hợp đồng Rejected bị state machine hiện tại chặn 409.
- RequestRevision: instance/hồ sơ → RevisionRequested; các bước sau → Cancelled. Chủ hồ sơ sửa theo quyền nghiệp vụ rồi gửi qua API TASK-47 với idempotency key mới; TASK-46 tạo **instance mới**, không mở lại instance đã kết thúc.
- Hai endpoint âm có ý nghĩa riêng, **không dùng `OnReject` trong cấu hình để biến Reject thành RequestRevision**. Đây là quy tắc Sprint 2 đã chốt; tránh suy diễn từ mô tả cũ trong tài liệu chọn người duyệt.
- Ghi history hành động với actor JWT, thời gian server, comment, step ID, trạng thái bước trước/sau. Mỗi bước bị hủy có thêm history `Cancel`, Waiting → Cancelled. Bước bị hủy không được giả lập `ActedByUserId`/`ActedAt` như đã duyệt.
- Kiểm tra chuỗi bước khớp định nghĩa, thứ tự liên tục, các bước trước Approved, bước sau Waiting/chưa xử lý. Không thay đổi DefinitionId hoặc sửa phiên bản workflow đang chạy.
- Quyết định không có replay thành công kiểu submit: POST lại cùng step đã xử lý trả 409. Bắt buộc truyền stepInstanceId ngăn việc retry vô tình duyệt bước kế nếu cùng một người nhận hai bước liên tiếp.

## 5. Transaction, concurrency và migration

`WorkflowDecisionUnitOfWork` tại API composition root cho WorkflowDbContext và ContractsDbContext dùng chung **connection và transaction PostgreSQL**. TASK-54 tiếp tục sở hữu chuyển trạng thái nghiệp vụ. Lỗi sau khi save Workflow hoặc sau khi TASK-54 save Contract/Addendum sẽ rollback toàn bộ dữ liệu trong transaction.

Save bước Pending cũ thành kết quả trước, sau đó mới save bước kế thành Pending, vẫn trong một transaction. Cách này tôn trọng partial unique index chỉ cho một Pending/instance mà không phụ thuộc thứ tự UPDATE trong batch EF. `xmin` trên instance/step bắt xung đột; request thua trả 409. Không bỏ unique index hoặc vô hiệu hóa concurrency token.

Migration `20261203163258_AddCancelledWorkflowStepStatus` chỉ mở rộng CHECK `ck_workflow_step_instances_status` để chấp nhận `Cancelled`; không sửa migration đã tồn tại. Snapshot khớp entity/configuration hiện tại. Nâng cấp từ schema cũ đã được test với dữ liệu Pending có sẵn. Down migration yêu cầu xử lý các dòng Cancelled trước, vì CHECK cũ không chấp nhận trạng thái này; không rollback migration tùy tiện trên dữ liệu thật.

**Giới hạn:** InMemory không có transaction/rollback thật. TASK-54 publish domain event ngay trong quá trình sync, trước commit transaction ngoài. Rollback bảo vệ dữ liệu DB, không thể thu hồi tác động bên ngoài do event handler đã thực hiện. Khi nối notification/dịch vụ ngoài cần phối hợp TASK-54 về outbox hoặc cơ chế sau commit; TASK-53 chưa triển khai outbox.

## 6. HTTP status

| Status | Tình huống |
|---|---|
| 200 | Quyết định và transaction hoàn tất |
| 400 | Thiếu/rỗng stepInstanceId, JSON sai/thừa trường, comment quá dài hoặc thiếu lý do reject/revision |
| 401 | Thiếu/sai JWT hoặc subject không phải UUID hợp lệ khác rỗng |
| 403 | Tài khoản khóa/không tồn tại hoặc không phải người được giao; không có ADMIN bypass |
| 404 | Instance không tồn tại hoặc step không thuộc instance được chỉ định |
| 409 | Bước đã xử lý/chưa tới lượt, workflow kết thúc, cấu trúc không nhất quán, xmin/unique/FK xung đột hoặc trạng thái nghiệp vụ không cho chuyển theo TASK-54 |
| 422 | TASK-67 không tìm được người cho bước kế hoặc loại hồ sơ chưa có adapter |
| 500 | Lỗi ngoài dự kiến; transaction PostgreSQL rollback; không coi request đã thành công |

Lỗi theo middleware/ProblemDetails chung của repo; validation có thể có `errors`, frontend không phụ thuộc nguyên văn câu tiếng Việt. 401 có thể chỉ có status do authentication middleware.

## 7. Tích hợp TASK-52/55/56

1. Dùng `workflowInstanceId` và `stepInstanceId` từ inbox TASK-51; không dùng entityId làm route ID và không gửi userId.
2. Ba nút gọi ba route riêng. Reject/RequestRevision mở hộp nhập lý do, trim và kiểm tra trước POST; backend vẫn kiểm tra lại.
3. Khóa nút khi đang gửi. Sau 200 tải lại inbox, badge, timeline và trạng thái hồ sơ. Không tự suy ra next assignee từ role/cấu hình client.
4. Gặp 403/409 tải lại dữ liệu, không tự POST sang step mới. Gặp 422 hiển thị lỗi và cho phối hợp cấu hình/nhân sự; bước hiện tại vẫn chưa bị tiêu thụ.
5. TASK-55 có thể bổ sung chính sách quyền tổng quát, nhưng phải giữ kiểm tra đúng assignee/trạng thái trong service, không cho quyền ADMIN bỏ qua APR-01. Hiện endpoint chưa dùng một permission `workflow.approve` riêng.
6. Timeline/Frontend cần hiển thị bước `Cancelled` và history `Cancel`. Không sửa Frontend trong TASK-53.

Lý do được giữ đầy đủ tối đa 1000 ký tự trong workflow history/comment. TASK-54 hiện chỉ giữ tối đa 500 ký tự trong `Contract.CancelledReason`; UI cần đọc history để xem lý do đầy đủ. Không thay đổi schema nghiệp vụ ngoài phạm vi.

## 8. Chạy và kiểm thử

Tại root repository, cấu hình ConnectionStrings theo hướng dẫn chạy dự án. Development startup hiện áp dụng migration qua DbContext thống nhất. Có thể áp dụng chủ động:

```powershell
dotnet ef database update --project src/Api/Qtkd.Api.csproj --startup-project src/Api/Qtkd.Api.csproj --context QtkdDbContext
dotnet build --no-restore
dotnet test --no-build --no-restore
```

`--no-restore` dùng khi đã restore dependencies. `dotnet-ef` máy kiểm tra là 10.0.13, runtime EF 10.0.14: scaffold thành công nhưng CLI cảnh báo tool cũ. Có thể thống nhất tool đúng 10.0.14 theo quy ước nhóm; không hạ runtime hoặc đổi các package chỉ để ẩn cảnh báo. Build hiện không có cảnh báo version conflict.

Chạy PostgreSQL test bằng tài khoản có quyền tạo/drop **database test riêng** (không trỏ vào database nghiệp vụ để seed thủ công):

```powershell
$env:TASK43_POSTGRES_CONNECTION='Host=127.0.0.1;Port=55443;Username=task43_test;Database=postgres'
dotnet test --no-restore --filter 'FullyQualifiedName~WorkflowDecision'
dotnet test --no-build --no-restore --filter 'Database=PostgreSQL'
```

Tên biến môi trường giữ từ fixture TASK-43. Fixture tạo database ngẫu nhiên, migrate/seed và drop sau chạy. Không đặt biến thì PostgreSQL tests **Skipped**, không được báo là đã kiểm thử database thật.

Kết quả kiểm tra TASK-53 ngày 03/12/2026 trên PostgreSQL 18.6:

| Nhóm | Provider/phạm vi | Kết quả |
|---|---|---|
| `WorkflowDecisionUnitTests` | EF InMemory, mock directory/resolver/outcome/UoW | 29 đạt |
| `WorkflowDecisionApiTests` | HTTP/JWT, EF InMemory, Task54 thật | 17 đạt |
| `WorkflowDecisionPostgresTests` | PostgreSQL thật, HTTP và migration | 12 đạt |

Kiểm tra toàn solution sau thay đổi: `dotnet build --no-restore` đạt, **0 warning / 0 error**; `dotnet test --no-build --no-restore` với biến PostgreSQL đã đặt đạt **465/465, 0 skipped**: 300 Unit Test và 165 Integration Test. Trong 165 Integration Test có **35 PostgreSQL thật** (12 TASK-53, 23 hồi quy TASK-43/46/51); 130 test còn lại dùng InMemory. Log local: `temp/task53-build-final.log`, `temp/task53-test-full.log`, `temp/task53-targeted.log` (thư mục temp không đưa vào Git).

PostgreSQL tests kiểm tra: partial Pending unique index; đóng workflow và Cancelled CHECK; Addendum adapter; rollback sau lỗi FK ở save kích hoạt bước kế; rollback cả Contract sau event handler lỗi sau Task54 save; hai approve đồng thời; approve/reject đồng thời; bước kế cùng actor không bị duyệt lặp; không có người bước sau; quyền/JWT/lý do; luồng submit → approve cuối; revision gửi lại instance mới/reject không gửi lại; nâng schema cũ có dữ liệu và xác nhận không có model changes/migration còn thiếu.

Không dùng InMemory làm bằng chứng về transaction, unique index hoặc concurrency PostgreSQL. Hook giả lập lỗi/race nằm trong fixture test, không nằm trong production service.

## 9. File chính cần đọc khi phát triển tiếp

- `src/Modules/Workflow/DTOs/WorkflowDecisionDtos.cs`: contract JSON.
- `src/Modules/Workflow/Services/WorkflowDecisionService.cs`: điều phối và kiểm tra APR.
- `src/Modules/Workflow/Controllers/WorkflowController.cs`: route/JWT và `/info`.
- `src/Api/Persistence/WorkflowDecisionUnitOfWork.cs`: transaction liên module.
- `src/BuildingBlocks/Workflow/WorkflowDecisionUnitOfWork.cs`: abstraction để module không phụ thuộc API/Contracts implementation.
- `src/Api/Migrations/20261203163258_AddCancelledWorkflowStepStatus.cs`: CHECK mới.
- `tests/UnitTests/WorkflowDecisionUnitTests.cs` và các file `tests/IntegrationTests/WorkflowDecision*`: kiểm thử TASK-53.

Khi thêm loại hồ sơ, phải có adapter kết quả và transaction bao phủ DbContext nghiệp vụ mới trước khi mở hỗ trợ trong service. Giữ phiên bản định nghĩa đã chốt và optimistic concurrency; không thay thế bằng thao tác cập nhật status trực tiếp từ controller.

### Danh sách file thay đổi của TASK-53

| Nhóm | File (đường dẫn từ root repo) |
|---|---|
| API/DTO/service | `src/Modules/Workflow/Controllers/WorkflowController.cs`; `src/Modules/Workflow/DTOs/WorkflowDecisionDtos.cs`; `src/Modules/Workflow/Services/WorkflowDecisionService.cs` |
| Entity/DI | `src/Modules/Workflow/Entities/WorkflowEntities.cs`; `src/Modules/Workflow/Extensions/WorkflowModuleExtensions.cs`; `src/Api/Extensions/PersistenceExtensions.cs` |
| Transaction | `src/BuildingBlocks/Workflow/WorkflowDecisionUnitOfWork.cs`; `src/Api/Persistence/WorkflowDecisionUnitOfWork.cs` |
| Migration | `src/Api/Migrations/20261203163258_AddCancelledWorkflowStepStatus.cs`; file `.Designer.cs` cùng tên; `src/Api/Migrations/QtkdDbContextModelSnapshot.cs` |
| Unit Test | `tests/UnitTests/WorkflowDecisionUnitTests.cs` |
| Integration Test | `tests/IntegrationTests/WorkflowDecisionApiTests.cs`; `WorkflowDecisionPostgresTests.cs`; `WorkflowDecisionTestData.cs` trong cùng thư mục |
| Hỗ trợ test | `tests/IntegrationTests/PostgresWorkflowFixture.cs`; `tests/IntegrationTests/WorkflowConfigurationApiTests.cs` (danh sách `/info` có thêm ba endpoint thật) |
| Tài liệu | `docs/sprint-2/task53-workflow-decision-api-guide.md`; `docs/sprint-2/task38-44-ui-api-contract.md` |

Không thay đổi Frontend, service submit/inbox/chọn người duyệt hoặc implementation Contracts của đồng đội. Không commit, push, merge hay chuyển nhánh. Sau kiểm thử đã dừng PostgreSQL cluster tạm và xác nhận không còn database test ngẫu nhiên.
