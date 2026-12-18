# Hướng dẫn bàn giao TASK-46 — Gửi duyệt Workflow chống trùng

> **Sprint:** 02 · **PBI:** PB-14 · **Phụ trách:** Huy  
> **Nhánh thực hiện:** `feature/huy-task-46-51-53`  
> **Ngày cập nhật:** 03/12/2026

## 1. Phạm vi và phần được tái sử dụng

TASK-46 khởi tạo một lần chạy Workflow theo definition đang Active, gán người xử lý qua dịch vụ TASK-67 và chống tạo trùng khi gọi lại hoặc gửi đồng thời. Phần triển khai tiếp tục hoàn thiện `WorkflowSubmissionService` đã có trên nhánh, không tạo engine thứ hai.

| Phần phụ thuộc | Trạng thái sử dụng trong TASK-46 |
|---|---|
| TASK-41 | Dùng sáu bảng Workflow, FK, CHECK và partial unique index đã có; không thêm migration |
| TASK-42 | Dùng definition Contract/Addendum và tài khoản mẫu đã seed trong Development |
| TASK-43 | Đọc definition đang Active, giữ `DefinitionId`/`StepDefinitionId` theo version đã chọn |
| TASK-67 | Giữ nguyên `IWorkflowAssigneeResolver`/`WorkflowAssigneeResolver`; gọi service đã đăng ký DI, không viết lại chọn người ít việc |
| TASK-47 | Giữ nguyên kiểm tra CTR-02, trạng thái hợp đồng, quyền truy cập hồ sơ và HTTP endpoint gửi hợp đồng của đồng đội |

**Ranh giới:** TASK-46 là phần Workflow phía sau interface liên module `IWorkflowSubmissionClient`. Nhánh hiện tại đã có `POST /api/v1/contracts/{id}/submit` của TASK-47 nhận `Idempotency-Key` và gọi interface này. Không tạo thêm `/api/v1/workflow/submit` cho phép caller bỏ qua kiểm tra nghiệp vụ của Contracts.

TASK-51 (inbox) và TASK-53 (approve/reject/request revision/chuyển bước) **chưa được triển khai trong lượt này**. Endpoint timeline đã có từ TASK-59, không phải phần mới của TASK-46.

Tài liệu [TASK-67](./task67-assignee-resolution-for-task46.md) đang gắn nhầm approve/reject/chuyển bước với TASK-46. Theo Sprint Backlog, TASK-46 là gửi duyệt chống trùng; phần hướng dẫn approve/reject trong tài liệu đó dành cho TASK-53.

## 2. Các file chính

| File | Vai trò |
|---|---|
| [WorkflowSubmissionService.cs](../../src/Modules/Workflow/Services/WorkflowSubmissionService.cs) | Tạo instance, replay, khóa transaction, lưu cache và xử lý xung đột |
| [WorkflowContracts.cs](../../src/BuildingBlocks/Workflow/WorkflowContracts.cs) | Interface và DTO nội bộ đã có, không thay đổi chữ ký trong TASK-46 |
| [WorkflowAssigneeResolver.cs](../../src/Modules/Workflow/Services/WorkflowAssigneeResolver.cs) | Dịch vụ TASK-67 được tái sử dụng nguyên trạng |
| [WorkflowModuleExtensions.cs](../../src/Modules/Workflow/Extensions/WorkflowModuleExtensions.cs) | Đăng ký DI đã có cho submission client/resolver |
| [WorkflowController.cs](../../src/Modules/Workflow/Controllers/WorkflowController.cs) | `/info` đã được sửa để chỉ liệt kê các route Workflow thực sự tồn tại |
| [ContractService.cs](../../src/Modules/Contracts/Services/ContractService.cs) | Caller TASK-47 hiện tại; không sửa trong TASK-46 |

## 3. Interface và dữ liệu vào/ra

```csharp
public sealed record WorkflowSubmissionRequest(
    string EntityType,
    Guid EntityId,
    Guid SubmittedByUserId,
    string? IdempotencyKey = null,
    string? Comment = null);

public sealed record WorkflowSubmissionResult(
    Guid WorkflowInstanceId,
    int CurrentStepOrder,
    Guid CurrentAssigneeUserId,
    string Status,
    bool IsIdempotentReplay = false);
```

Các phương thức `IWorkflowSubmissionClient`:

- `SubmitAsync(request, ct)`: tạo lần chạy hoặc trả snapshot đã lưu.
- `FindByIdempotencyKeyAsync(userId, key, entityType, entityId, ct)`: tra cứu lần gửi đã thành công, chưa hết hạn. Caller nên truyền cả loại hồ sơ và ID để kiểm tra khóa có thuộc đúng hồ sơ không.
- `RollbackSubmissionAsync(instanceId, userId, key, ct)`: hàm bù trừ đã có cho caller khi lưu hồ sơ nghiệp vụ lỗi; không phải API HTTP. Xem giới hạn ở mục 9 trước khi sử dụng.

Ví dụ gọi nội bộ từ module nghiệp vụ sau khi đã xác thực, phân quyền và kiểm tra hồ sơ:

```csharp
var result = await workflowSubmissionClient.SubmitAsync(
    new WorkflowSubmissionRequest(
        "Contract", contractId, currentUserId,
        idempotencyKey, "Đề nghị duyệt hợp đồng"),
    cancellationToken);
```

`EntityType` được chuẩn hóa qua parser hiện có; dùng các tên chuẩn `Contract`, `Addendum`, `PriceList`, `PaymentStatement` khi tích hợp. `EntityId` và `SubmittedByUserId` không được là GUID rỗng. Comment được trim, tối đa 1.000 ký tự; key được trim, tối đa 100 ký tự.

Interface vẫn giữ key tùy chọn để tương thích caller cũ. **Caller mới phải chủ động gửi một key ổn định cho mỗi thao tác gửi duyệt.** Không có key thì service vẫn chặn hai Running cho một hồ sơ, nhưng không lưu kết quả replay; lần gọi tiếp theo sẽ nhận 409.

## 4. Luồng xử lý và dữ liệu được lưu

1. Kiểm tra dữ liệu request, chuẩn hóa loại hồ sơ/key/comment.
2. Trên PostgreSQL, mở transaction và khóa lần lượt theo `(user, key)` nếu có key, rồi `(entityType, entityId)`.
3. Đọc `idempotency_records`: nếu có kết quả chưa hết hạn, đúng hồ sơ thì trả lại ngay. Replay không đọc definition mới hay chọn lại người.
4. Nếu chưa có replay, kiểm tra hồ sơ chưa có instance `Running`.
5. Đọc definition Active của loại hồ sơ cùng các step; thiếu definition/bước hoặc thứ tự không liên tiếp từ 1 thì trả 422.
6. Gọi `LoadPendingCountsAsync` và `ResolveAssigneeUserIdAsync` của TASK-67 cho từng bước. Bất kỳ bước nào không có người phù hợp thì trả 422, không tạo một phần workflow.
7. Tạo `WorkflowInstance` Running và các `WorkflowStepInstance` tham chiếu đúng step definition của version được chọn.
8. Bước đầu là **Pending**, `CurrentStepOrder=1`; các bước sau là **Waiting**. Theo phần TASK-67 đã merge, mọi bước đều đã chốt đúng một `AssigneeUserId` từ lúc gửi; chỉ bước đầu được cộng vào số Pending tạm khi phân công.
9. Thêm một `WorkflowHistory` với action Submit; lưu kết quả thành công vào `idempotency_records` nếu có key.
10. SaveChanges và commit transaction. Instance, step, history và cache thành công được ghi trong cùng transaction PostgreSQL.

Service chỉ tạo các bản ghi Workflow, không tự kiểm tra khách hàng, tệp hợp đồng hoặc đổi trạng thái Contract. Các phần đó vẫn do TASK-47 thực hiện. Người gửi được coi là ID đã được caller tin cậy xác định; đây không phải interface cho dữ liệu actor tùy ý từ client.

## 5. Quy tắc Idempotency-Key

| Nội dung | Hành vi hiện tại |
|---|---|
| Phạm vi key | `(SubmittedByUserId, IdempotencyKey)`; hai user có thể dùng cùng chuỗi key cho các hồ sơ khác nhau |
| Hồ sơ gắn với key | SHA-256 của chuỗi canonical `EntityType:EntityId`, lưu hex 64 ký tự trong `RequestHash` |
| Payload được hash | Loại hồ sơ và ID, **không hash comment hay toàn bộ nội dung Contract** |
| Kết quả lưu | `WorkflowSubmissionResult` JSON camelCase trong `ResponseBody` jsonb, `ResponseStatus=200` |
| Thời hạn | 24 giờ từ lần gửi thành công; replay không gia hạn thời hạn |
| Cùng user/key, đúng hồ sơ, còn hạn | Cùng ID workflow/bước/người xử lý/status của lần đầu; chỉ metadata `IsIdempotentReplay` chuyển true |
| Cùng user/key cho hồ sơ khác, còn hạn | 409; không tạo workflow cho hồ sơ thứ hai |
| Khác key nhưng cùng hồ sơ đang Running | 409; không cache lỗi thất bại |
| Key đã hết hạn | Không replay; vẫn phải kiểm tra Running. Chỉ khi không còn Running mới có thể tạo lần chạy mới và cập nhật record hết hạn |
| Comment thay đổi khi retry cùng key | Snapshot/lịch sử lần đầu được giữ; không sửa comment của lần đầu |

**Không dùng cùng một key cho một lần gửi lại sau khi yêu cầu chỉnh sửa nếu muốn tạo workflow mới.** Sinh key mới cho thao tác mới; chỉ tái sử dụng key cũ cho retry cùng thao tác. Nếu key cũ vẫn còn hạn, replay vẫn trả snapshot lần đầu dù instance đã đổi trạng thái. Muốn xem trạng thái hiện tại cần đọc dữ liệu workflow/timeline, không dùng snapshot idempotency.

Client nên giữ key trong suốt thời gian retry do timeout/mạng, không sinh key mới cho mỗi lần thử lại. Các lỗi validation/phân công không được cache như kết quả thành công; sửa dữ liệu rồi thử lại cùng key được nếu chưa có kết quả thành công tương ứng.

## 6. Chống đồng thời và rollback

TASK-46 dùng PostgreSQL `pg_advisory_xact_lock`, resource được hash SHA-256 rồi lấy signed 64-bit theo big-endian để nhất quán giữa các process. Resource có namespace `workflow-submit:` và tách khóa key khỏi khóa hồ sơ.

- Thứ tự khóa cố định: key trước, hồ sơ sau. Cùng key phải đợi request trước commit/rollback rồi mới đọc cache.
- Khóa nằm trong PostgreSQL nên phối hợp được nhiều process API dùng cùng database, không dùng `SemaphoreSlim` hoặc cache trong RAM.
- Mọi thao tác chờ/truy vấn có CancellationToken. Khóa transaction được giải phóng khi transaction kết thúc.
- Partial unique index `uq_workflow_instances_entity_running` vẫn là chốt bảo vệ DB nếu có writer không sử dụng service.
- Unique index `uq_idempotency_records_user_id_idempotency_key` vẫn chặn record trùng user/key.
- Khi SaveChanges thất bại, phải rollback transaction PostgreSQL trước khi truy vấn lại cache. Service hiện làm việc này và chỉ coi unique violation đúng constraint là xung đột/replay; không dùng so khớp chuỗi thông báo lỗi hoặc che lỗi DB khác thành replay.

Không sửa model/migration để thực hiện khóa này. Các ràng buộc TASK-41 tiếp tục được giữ; InMemory không thực hiện advisory lock hoặc chứng minh được transaction/unique index.

## 7. Gọi qua HTTP endpoint TASK-47 hiện có

```http
POST /api/v1/contracts/{contractId}/submit
Authorization: Bearer <access_token>
Idempotency-Key: <mot-key-on-dinh-cho-thao-tac>
Content-Type: application/json
```

```json
{ "comment": "Đề nghị duyệt hợp đồng" }
```

TASK-47 lấy actor theo phiên đăng nhập, kiểm tra hồ sơ và gọi `IWorkflowSubmissionClient`. Không thay body thành `WorkflowSubmissionRequest`: đó là DTO **nội bộ**, không phải contract HTTP của Contracts.

Response HTTP thành công là `ContractSubmitResultDto` của TASK-47, gồm:

| Trường | Ý nghĩa |
|---|---|
| `contract` | DTO hợp đồng do Contracts đọc/map; không phải snapshot được TASK-46 cache |
| `workflowInstanceId` | ID lần chạy Workflow |
| `currentStepOrder` | 1 khi mới tạo |
| `currentAssigneeUserId` | Người duyệt đã chọn cho bước đầu |
| `isIdempotentReplay` | false ở lần tạo; true khi lấy lại kết quả thành công |

Ví dụ riêng cấu trúc kết quả **nội bộ Workflow** (UUID là minh họa, không phải một bản ghi thật):

```json
{
  "workflowInstanceId": "019b0000-4600-7000-8000-000000000001",
  "currentStepOrder": 1,
  "currentAssigneeUserId": "019318a0-0300-7000-8000-000000000300",
  "status": "Running",
  "isIdempotentReplay": false
}
```

Lần replay trả cùng các trường kết quả, `isIdempotentReplay=true`. Đây không phải cam kết body HTTP chứa toàn bộ `contract` sẽ byte-for-byte giống lần đầu: phần Contracts vẫn do TASK-47 quản lý.

| Lỗi | Tình huống phía Workflow |
|---|---|
| 400 | Actor/hồ sơ GUID rỗng, loại hồ sơ sai, key quá 100 ký tự, comment quá 1.000 ký tự |
| 409 | Key còn hạn đã dùng cho hồ sơ khác; hồ sơ đã có Running; unique constraint xung đột |
| 422 | Không có cấu hình Active, bước rỗng/sai thứ tự, hoặc không phân công được một bước qua TASK-67 |
| 5xx | Lỗi hạ tầng/DB khác; không giả thành công. Retry giữ key cũ để kiểm tra kết quả đã commit nếu có |

404, kiểm tra CTR-02 và phân quyền hồ sơ là trách nhiệm của endpoint/caller TASK-47. TASK-46 không thêm route công khai hoặc policy mới cho Contracts.

## 8. Chạy và kiểm thử

Theo [README](../../README.md), chạy PostgreSQL rồi API bằng .NET 10:

```powershell
docker compose up -d postgres
dotnet restore QtkdSolution.sln
dotnet run --project src/Api/Qtkd.Api.csproj --launch-profile http
```

Dùng Swagger tại `http://localhost:5210/swagger`, tạo/chọn một hợp đồng hợp lệ qua chức năng Contracts, gửi duyệt với key rồi gửi lại đúng key để kiểm tra replay. Không gọi `/workflow/submit`, `/workflow/inbox`, approve/reject vì các route này chưa có.

Các test mới:

| File | Môi trường | Phạm vi |
|---|---|---|
| [WorkflowSubmissionUnitTests.cs](../../tests/UnitTests/WorkflowSubmissionUnitTests.cs) | InMemory, resolver giả để kiểm chứng service có gọi dependency | 16 ca: ghi đầy đủ instance/steps/history/cache, replay, user scope, TTL, Running conflict, request/definition sai, lỗi phân công bước sau, tương thích lời gọi không key |
| [WorkflowSubmissionApiTests.cs](../../tests/IntegrationTests/WorkflowSubmissionApiTests.cs) | HTTP TestServer + InMemory, resolver TASK-67 thật | 3 ca: endpoint TASK-47 chuyển header và replay; lỗi CTR-02 không tạo workflow/cache; quyền sở hữu không bị bỏ qua |
| [WorkflowSubmissionPostgresTests.cs](../../tests/IntegrationTests/WorkflowSubmissionPostgresTests.cs) | PostgreSQL thật, resolver TASK-67 thật | 7 ca nêu dưới đây |

Bảy ca PostgreSQL TASK-46:

1. **10 lời gọi Workflow đồng thời cùng key**: tất cả nhận cùng workflow/result; 1 tạo mới, 9 replay; đúng 1 instance, 3 step, 1 history và 1 record key.
2. 10 lời gọi cùng hồ sơ nhưng khác key: đúng 1 thành công, các lời gọi còn lại 409.
3. Cùng user/key gửi đồng thời cho hai hồ sơ: chỉ một thắng, một 409.
4. Gây lỗi FK thật khi ghi history: rollback cả instance/steps/key; retry cùng key thành công.
5. Bỏ qua service, ghi trực tiếp EF để kiểm tra unique Running và unique user/key trên PostgreSQL.
6. Bước đầu hợp lệ nhưng bước sau thiếu người: 422, không lưu một phần workflow/key.
7. HTTP gửi hợp đồng và replay tuần tự trên PostgreSQL qua endpoint TASK-47 hiện có.

Các ca đồng thời 1–3 gọi interface Workflow bằng các DI scope/DbContext riêng; **không phải** cam kết 10 HTTP request gửi hợp đồng đồng thời đều trả 200. Xem giới hạn liên module ở mục 9.

Chạy test (sau restore):

```powershell
dotnet test --no-restore --filter 'FullyQualifiedName~WorkflowSubmission|FullyQualifiedName~WorkflowAssigneeResolver'
```

Test PostgreSQL tái sử dụng fixture của TASK-43. Cần server đang chạy và user có quyền CREATE DATABASE; thay connection string theo server test của mình:

```powershell
$env:TASK43_POSTGRES_CONNECTION = 'Host=127.0.0.1;Port=5432;Database=postgres;Username=postgres;Password=<mat_khau_test>'
dotnet test --no-restore --filter 'FullyQualifiedName~WorkflowSubmissionPostgresTests'
dotnet test --no-restore
dotnet build --no-restore
```

Tên biến `TASK43_POSTGRES_CONNECTION` được giữ để dùng chung hạ tầng test. Fixture tự tạo database ngẫu nhiên `qtkd_task43_test_<UUID>`, migrate/seed, rồi dọn riêng database đó; không thử trực tiếp trên database nghiệp vụ. Không đặt biến thì các test PostgreSQL skip rõ ràng, không tự chuyển thành InMemory.

### Kết quả kiểm tra

Kết quả test ngày 03/12/2026:

| Nhóm | Kết quả |
|---|---|
| Unit TASK-46 mới | 16/16 đạt, InMemory với resolver giả |
| HTTP integration TASK-46 mới | 3/3 đạt, InMemory với resolver TASK-67 thật |
| PostgreSQL TASK-46 mới | 7/7 đạt, DB thật |
| Unit TASK-67 chạy hồi quy | 11/11 đạt, không sửa resolver |
| Toàn solution, gồm các nhóm trên | 258 unit + 112 integration = **370/370 đạt**, không skip |
| Build `dotnet build --no-restore` | Thành công, **0 lỗi, 0 cảnh báo** |

PostgreSQL kiểm thử thực tế là bản **18.6 trên Windows**, cụm riêng cổng 55443; không coi đây là kiểm thử Docker PostgreSQL 16. Toàn suite có 17 test PostgreSQL thật (10 TASK-43 + 7 TASK-46). Database test đã được dọn và cụm PostgreSQL riêng đã dừng sau khi kiểm thử.

Hai test sẵn có cần đồng bộ với source đã merge: `/workflow/info` phải chứa 7 route thực có (gồm timeline), và test tranh chấp tạo cấu hình Addendum phải chuẩn bị loại hồ sơ chưa có Active trong database riêng vì TASK-42 hiện đã seed Addendum Active. Không thay seed của nhóm để sửa test.

## 9. Lưu ý và rủi ro cần bàn giao

1. **Ranh giới transaction:** instance/steps/history/key của Workflow là một transaction. Việc cập nhật trạng thái Contract của TASK-47 dùng DbContext/SaveChanges khác; chưa có một transaction chung giữa hai module. Caller đang dùng hàm bù trừ `RollbackSubmissionAsync`. Cần phối hợp TASK-47/TASK-49 để kiểm tra đầy đủ lỗi/cạnh tranh giữa lúc Workflow commit và lúc Contract lưu, trước khi cam kết tính nguyên tử cho toàn bộ HTTP submit.
2. **Không tự retry/rollback mù:** `RollbackSubmissionAsync` đã tồn tại từ trước, chỉ xử lý instance Running chưa có bước được thao tác; không phải cơ chế giao dịch phân tán. Đặc biệt cần review cạnh tranh giữa request tạo mới và request replay khi caller Contracts lưu thất bại. TASK-46 không sửa nghiệp vụ bù trừ của TASK-47.
3. **Phân quyền HTTP:** service là API nội bộ, không tự xác thực actor. `ContractsController` hiện chưa gắn `[Authorize]` ở class/action submit; nhánh có kiểm tra ownership khi request đã đăng nhập, nhưng đó không thay cho bắt buộc đăng nhập/quyền `contract.submit`. Đây là việc cần phối hợp chủ sở hữu TASK-47/TASK-55, không thêm endpoint Workflow công khai để né kiểm tra.
4. **Cân bằng tải:** khóa theo hồ sơ/key bảo đảm chống trùng, không khóa toàn bộ danh sách ứng viên giữa các hồ sơ khác nhau. Hai hồ sơ khác nhau gửi cùng lúc vẫn có thể chọn cùng ứng viên từ cùng snapshot số Pending. TASK-67 được giữ nguyên; không cam kết phân phối tải toàn cục tuyệt đối.
5. **Nhân sự tương lai:** các bước Waiting đã được TASK-67 chốt người từ lúc gửi. Khi phát triển TASK-53 cần quyết định kiểm tra/chọn lại nếu người đó bị khóa trước khi tới lượt; không thực hiện approve/chuyển bước trong TASK-46.
6. **Lịch sử FromStatus:** phần có sẵn đang ghi `Draft` khi tạo lịch sử Submit; Workflow request chưa mang trạng thái nguồn. Nếu caller gửi lại từ RevisionRequested, cần phối hợp caller để cung cấp/ghi đúng trạng thái nguồn, không suy diễn TASK-46 đã đồng bộ mọi trạng thái hợp đồng.
7. **TTL và dữ liệu cache:** 24 giờ là thời hạn replay, không phải thời hạn workflow. Không xóa Running chỉ vì key hết hạn. Không sửa tay ResponseBody/RequestHash hoặc dọn record còn hiệu lực.
8. **Giữ version:** instance đang chạy tiếp tục dùng definition/step version đã lưu. Cấu hình mới chỉ dùng cho lần gửi mới; đừng cập nhật hàng loạt instance cũ sang version mới.
9. **Tác vụ tiếp theo:** TASK-51 dùng bước Pending/AssigneeUserId đã có để làm inbox; TASK-53 xử lý quyền assignee và chuyển trạng thái. Hai task này vẫn chưa được thực hiện.

Tham khảo thêm [hướng dẫn TASK-43](./task43-workflow-configuration-api-guide.md), [TASK-41](./task41.md), [TASK-42](./task42.md) và [dịch vụ chọn người TASK-67](./task67-assignee-resolution-for-task46.md).
