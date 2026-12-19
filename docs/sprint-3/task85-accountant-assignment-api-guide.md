# TASK-85 — API gán Kế toán phụ trách hợp đồng

Ngày bàn giao: 18/12/2026. Nhánh: `Huy`.

## Yêu cầu và phạm vi

Nguồn: `docs/sprint-3/Nhom3_SprintPlan (2).xlsx`, sheet **Sprint Backlog**, dòng **89**, cột D/E/L. TASK-85 giao cho Huy, phụ thuộc TASK-84. Tiêu chí: Admin hoặc Quản lý Kế toán có quyền `contract.assign_accountant` gán/đổi người phụ trách hợp đồng đã duyệt; người nhận thuộc phòng Kế toán và đang hoạt động; ghi lịch sử người gán/thời điểm; chưa có người phụ trách thì chưa lập được bảng thanh toán.

Đã hoàn thiện phần độc lập: controller, DTO, validation, phân quyền từ database, tạo dữ liệu audit theo model hiện có, hợp đồng lưu nguyên tử và guard dành cho bên lập thanh toán. Chỉ sửa phạm vi TASK-85. Không sửa Frontend TASK-86, không thêm cột/index/migration hoặc tài khoản demo của TASK-84, không triển khai bộ tính/lập thanh toán TASK-88.

## Trạng thái phụ thuộc

**Chưa đủ điều kiện nghiệm thu tích hợp toàn bộ TASK-85.** TASK-84 chưa được merge; `Contract` hiện chưa có `payment_owner_user_id`. Runtime dùng `UnavailableContractAccountantStore`, trả **409** với detail bắt đầu:

```text
CONTRACT_ACCOUNTANT_DEPENDENCY_NOT_READY
```

Fallback không trả người phụ trách giả, không lưu vào dictionary/cache, không dùng cột `OwnerUserId` làm người phụ trách thanh toán. `OwnerUserId` hiện có vẫn là chủ hồ sơ hợp đồng. Các lỗi quyền/input/trạng thái tham chiếu được kiểm tra độc lập trước lỗi phụ thuộc khi gán.

Storage test nằm trong `tests/Shared/Task85TestAccountantStore.cs`, chỉ link vào project test. Không có mock trong production. Chưa ghi lịch sử hoặc cập nhật người phụ trách bền vững trên database thật.

| Phần | Hiện trạng |
| --- | --- |
| API gán/đổi, quyền, validation | Đã có và được kiểm thử |
| Audit người gán/thời điểm, trước-sau | Service tạo `AuditLog` thật theo model sẵn có; chờ adapter lưu bền vững |
| Cột/index/migration/seed tài khoản TASK-84 | Chờ thành viên phụ trách, không triển khai thay |
| Cập nhật owner và audit trong cùng transaction | Port đã quy định; adapter thật còn chờ tích hợp |
| Chặn lập thanh toán nếu thiếu/sai người phụ trách | Guard đã có; TASK-88 cần gọi và giữ lease tới sau khi ghi bảng thanh toán |

## API

```text
PUT /api/v1/contracts/{contractId}/accountant
Authorization: Bearer <JWT>
Content-Type: application/json
```

Body:

```json
{
  "paymentOwnerUserId": "<UUID người dùng phòng TCKT>"
}
```

Thành công sau khi có adapter thật: **200**, DTO:

```json
{
  "contractId": "<UUID hợp đồng>",
  "paymentOwnerUserId": "<UUID người phụ trách>",
  "assignedBy": "<UUID người gán>",
  "assignedAt": "2026-12-18T08:00:00+00:00"
}
```

`assignedBy` lấy từ ID trong JWT, không nhận từ body. `assignedAt` lấy từ `TimeProvider.GetUtcNow()`. Metadata nullable trong snapshot cho trường hợp dữ liệu cũ chưa có lịch sử tương ứng; adapter nên lấy người/thời điểm gán cuối từ audit nếu có. Endpoint nằm trong Swagger `/swagger`, OpenAPI `/swagger/v1/swagger.json`.

Không có thao tác gỡ người phụ trách; UUID rỗng không có nghĩa là gỡ. Không thêm danh sách người dùng hoặc giao diện của TASK-86. Gửi lại cùng người phụ trách là idempotent: trả assignment hiện có, không ghi thêm lịch sử hoặc thay người/thời điểm gán trước.

## Validation và quyền

- Người gán và phòng ban phải đang hoạt động. Phải có quyền **contract.assign_accountant** từ vai trò hiện tại trong database.
- Ngoài quyền, người gán phải có vai trò **ADMIN**, hoặc vai trò **MANAGER** thuộc phòng **TCKT**. Quản lý phòng khác, nhân viên Kế toán, hoặc chỉ có claim Admin trong JWT đều không bỏ qua điều kiện database. ADMIN cũng cần quyền rõ ràng.
- Seed bổ sung quyền và gán vào MANAGER; cơ chế ADMIN nhận tất cả quyền hiện có cũng cấp quyền mới cho ADMIN. Do MANAGER dùng chung giữa các phòng, service vẫn kiểm tra phòng TCKT. Không thêm người dùng demo của TASK-84; tài khoản Quản lý Kế toán sẵn có được tái sử dụng trong test.
- Hợp đồng phải tồn tại. Trạng thái cho phép **Approved** hoặc **Active**; hỗ trợ cả sau duyệt lẫn khi đang khai thác. Draft, Submitted, UnderReview, Rejected, RevisionRequested, Expired và Cancelled bị chặn **409**. Không tự đồng bộ trạng thái hoặc sửa ngày hiệu lực.
- Người nhận phải tồn tại, đang hoạt động và thuộc phòng **TCKT** đang hoạt động. Không bắt buộc người nhận có vai trò STAFF: yêu cầu Excel giới hạn theo phòng và trạng thái, không theo cấp bậc.
- Actor, hợp đồng và người nhận được đọc lại sau khi lấy lease assignment. Khi lưu, adapter phải kiểm tra `xmin` của hợp đồng và cập nhật đúng owner/audit. `DbUpdateConcurrencyException` được service chuyển thành **409**.

| HTTP | Ý nghĩa |
| --- | --- |
| 400 | Thiếu/UUID rỗng, người nhận không hoạt động hoặc sai phòng |
| 401 | Chưa xác thực hoặc ID người gọi không hợp lệ |
| 403 | Không đủ vai trò/phòng/quyền để gán; sai người phụ trách khi kiểm tra lập thanh toán |
| 404 | Hợp đồng/người nhận không tồn tại |
| 409 | Hợp đồng chưa ở trạng thái cho phép, thiếu TASK-84/adapter, xung đột phiên bản; hoặc chưa có người phụ trách khi kiểm tra lập thanh toán |
| 500 | Lỗi storage/audit bất ngờ; không được trả thành công khi audit thất bại |

Lỗi sử dụng ProblemDetails hiện có.

## Tái sử dụng audit và persistence

Tái sử dụng `Contract`, `ContractStatus`, `ContractsDbContext`, `IdentityDbContext`, role/permission/department và model `Qtkd.Modules.Audit.Entities.AuditLog`. Module Contracts bổ sung tham chiếu Identity/Audit, không sao chép entity và không thêm package mới.

Audit cho mỗi lần thay đổi:

- `EntityType = Contract`, `EntityId = contractId`.
- `Action = AssignAccountant`, `Actor = actorId`, `Timestamp`/`CreatedAt` UTC.
- `BeforeJson` và `AfterJson` chứa `paymentOwnerUserId`; lần gán đầu có giá trị trước là null.
- `CorrelationId` lấy từ trace ID server, tối đa 100 ký tự theo mapping audit hiện có.

Không tự gọi `AuditDbContext.SaveChanges` riêng rồi mới cập nhật Contract: như vậy có thể có audit mà owner chưa thay đổi hoặc ngược lại. Port yêu cầu lưu cả hai nguyên tử; hiện audit module mới có scaffold persistence, chưa có transaction adapter phục vụ thao tác này.

## Điểm tích hợp sau khi nhóm trưởng merge

### TASK-84: `IContractAccountantStore`

`AcquireAsync(contractId)` trả `IContractAccountantSession` và giữ khóa hợp đồng tới dispose. Session:

1. `ReadAsync()` đọc owner từ cột thật của TASK-84 và metadata audit nếu có. Giá trị null có nghĩa đã đọc thành công và hợp đồng chưa có owner; không dùng null để biểu diễn lỗi schema/kết nối.
2. `SaveAsync(assignment, expectedContractVersion, audit)` cập nhật `payment_owner_user_id`, `Contract.UpdatedBy`/`UpdatedAt` và append audit trong cùng transaction. Kiểm tra `xmin` theo expected version, rollback mọi cập nhật nếu audit lỗi.
3. Dispose giải phóng khóa. Adapter phải bảo vệ reassignment giữa nhiều API instance, không dùng khóa chỉ có trong tiến trình.

Sau TASK-84, viết adapter lên entity/cột/index thực tế được merge và đăng ký `IContractAccountantStore` thay `UnavailableContractAccountantStore`. Hiện chưa có class adapter thật; không cần thay controller, request hoặc logic quyền. Mapping `payment_owner_user_id` vào DTO chi tiết hợp đồng do nhóm thống nhất với phần TASK-84/86; không thêm field EF bằng cách đoán trước trong TASK-85.

Adapter audit cần sử dụng persistence chuẩn đang có của nhóm; nếu dùng ContractsDbContext và AuditDbContext riêng, phải chia sẻ transaction/connection đúng cách. TASK-85 không tạo bảng lịch sử hoặc migration audit mới. Nếu audit schema chưa được triển khai, phải giữ lỗi phụ thuộc thay vì chỉ ghi log console hoặc bỏ audit.

### TASK-88: `IContractPaymentOwnerGuard`

Guard đã đăng ký trong DI. Bên lập thanh toán cần gọi:

```csharp
await using var ownerLease = await paymentOwnerGuard.AcquireForStatementAsync(contractId, actorId, ct);
// Thực hiện validation và ghi bảng thanh toán của TASK-88 khi lease còn hiệu lực.
// Dispose sau khi giao dịch ghi đã kết thúc.
```

Không có owner trả **409** `CONTRACT_ACCOUNTANT_REQUIRED`; actor khác owner trả **403**; owner hiện không còn đủ điều kiện hoạt động/phòng TCKT bị chặn. Thiếu storage TASK-84 trả **409** dependency, không coi như đã đủ điều kiện. Guard không yêu cầu quyền gán cho Kế toán lập thanh toán; quyền thao tác thanh toán do TASK-88 xử lý.

Phải dùng cùng giao thức khóa cho đổi owner và tạo bảng thanh toán. Guard giữ session đến sau write để không đổi người phụ trách giữa bước kiểm tra và ghi. Khi phối hợp với khóa kỳ TASK-82, nhóm cần thống nhất khóa theo hợp đồng/thứ tự lấy khóa, tránh hai adapter lấy khóa ngược thứ tự hoặc một adapter nhả khóa quá sớm. Điều kiện hợp đồng hiệu lực, kỳ chốt, bảng giá và tính tiền vẫn thuộc TASK-88, không nằm trong guard này.

**Chưa có endpoint lập bảng thanh toán trong nhánh để nối guard trực tiếp.** Acceptance chặn lập bảng thanh toán chưa được chứng minh qua luồng thanh toán thật; mới kiểm thử guard và điểm tích hợp.

### Lưu ý merge

- Merge TASK-84 trước, xác nhận kiểu nullable owner, tên property, FK/index và migration chạy sạch; không dùng người phụ trách thay chủ hồ sơ `OwnerUserId`.
- Nối store/audit nguyên tử rồi test với PostgreSQL thật; không đăng ký store nằm trong `tests/`.
- Nối guard tại TASK-88 trước khi công bố luồng thanh toán đáp ứng TASK-85.
- Kiểm thử bổ sung sau tích hợp: owner/audit persisted cùng transaction, audit lỗi rollback owner, hai request đổi owner cạnh tranh, đổi trạng thái hợp đồng cạnh tranh, tạo thanh toán/đổi owner giữa hai API instance, người nhận bị khóa hoặc chuyển phòng.
- Điểm dễ xung đột: `ContractsModuleExtensions.cs` (DI), `QtkdDataSeeder.cs` (quyền), csproj Contracts và hai csproj test. Không có thay đổi entity/mapping/migration/snapshot Contract trong TASK-85.

## Kiểm thử thực tế

Môi trường: .NET SDK 10.0.300; PostgreSQL 18.6 cục bộ. Database test riêng, tự dọn sau khi chạy; không chỉnh `qtkd_db`.

| Kiểm tra | Kết quả |
| --- | --- |
| Build solution | Pass, 0 lỗi; 5 cảnh báo NU1903 cho dependency `Microsoft.Bcl.Cryptography` 10.0.2 hiện có |
| Unit TASK-85 | 24/24 pass |
| Toàn bộ unit | 401/401 pass |
| HTTP/PostgreSQL TASK-85 | 5/5 pass |
| Lần chạy hồi quy tích hợp cuối | 15/15 pass: 5 TASK-85, 4 TASK-82, 2 TASK-78, 4 schema/seed TASK-68 |
| `git diff --check` | Pass |

Test phủ quyền Admin/Quản lý Kế toán; thiếu quyền dù là Admin; sai phòng/vai trò; người nhận bị khóa/sai phòng; trạng thái hợp đồng; input/reference; gán đầu/đổi/gửi lại cùng người; actor/thời điểm server; JSON audit trước-sau; audit lỗi/concurrency; dependency thiếu; guard chặn chưa có/sai owner và giữ lease khi lập thanh toán. Test HTTP còn thay trạng thái hợp đồng/người nhận ngay trước acquire để xác nhận service đọc lại trước khi lưu.

**Giới hạn kiểm thử:** quyền, vai trò, phòng ban, người dùng và Contract chạy trên PostgreSQL thật. Owner/audit dùng adapter test trong bộ nhớ vì TASK-84 chưa có. Lỗi audit/concurrency được inject; cạnh tranh lease được kiểm tra trong một tiến trình. Chưa xác nhận transaction owner/audit trên schema thật hoặc khóa giữa nhiều API instance. Chưa có bảng thanh toán thật được tạo. Không chạy toàn bộ integration suite hoặc các test seed cũ trỏ trực tiếp vào database phát triển.

Chạy lại:

```powershell
dotnet restore QtkdSolution.sln
dotnet build QtkdSolution.sln --no-restore -m:1
dotnet test tests/UnitTests/Qtkd.UnitTests.csproj --no-build --no-restore
$env:TASK85_POSTGRES_CONNECTION = '<connection PostgreSQL có quyền CREATE DATABASE>'
dotnet test tests/IntegrationTests/Qtkd.IntegrationTests.csproj --no-build --no-restore --filter FullyQualifiedName~ContractAccountantTask85PostgresTests
# Hồi quy liên quan:
$env:TASK82_POSTGRES_CONNECTION = $env:TASK85_POSTGRES_CONNECTION
$env:TASK78_POSTGRES_CONNECTION = $env:TASK85_POSTGRES_CONNECTION
dotnet test tests/IntegrationTests/Qtkd.IntegrationTests.csproj --no-build --no-restore --filter 'FullyQualifiedName~ContractAccountantTask85PostgresTests|FullyQualifiedName~ProductionTask82PostgresTests|FullyQualifiedName~ProductionTask78PostgresTests|FullyQualifiedName~PricingSchemaAndSeedTests'
Remove-Item Env:TASK85_POSTGRES_CONNECTION
Remove-Item Env:TASK82_POSTGRES_CONNECTION
Remove-Item Env:TASK78_POSTGRES_CONNECTION
git diff --check
```

Thiếu biến môi trường thì 5 test PostgreSQL được skip. Fixture TASK-85 tạo database `qtkd_task85_test_<UUID>` và chỉ xóa database đó; tái sử dụng web factory PostgreSQL của TASK-78 để khởi động API. Dữ liệu người nhận tạo trong test không phải seed production TASK-84.

## File thay đổi

- `src/Modules/Contracts/Controllers/ContractAccountantsController.cs`: PUT có JWT.
- `src/Modules/Contracts/DTOs/ContractAccountantDtos.cs`: request/response.
- `src/Modules/Contracts/Accountants/ContractAccountantAccess.cs`: quyền và điều kiện người nhận.
- `src/Modules/Contracts/Accountants/ContractAccountantPorts.cs`: store/session/guard và fallback dependency.
- `src/Modules/Contracts/Accountants/ContractAccountantService.cs`: validation, gán/đổi, audit, idempotency và concurrency.
- `src/Modules/Contracts/Accountants/ContractPaymentOwnerGuard.cs`: điểm kiểm tra dành cho TASK-88.
- `src/Modules/Contracts/Extensions/ContractsModuleExtensions.cs`: DI.
- `src/Modules/Contracts/Qtkd.Modules.Contracts.csproj`: tham chiếu Identity/Audit sẵn có.
- `src/Api/Persistence/QtkdDataSeeder.cs`: quyền `contract.assign_accountant` và gán MANAGER.
- `tests/Shared/Task85TestAccountantStore.cs`: adapter chỉ dùng cho test.
- `tests/UnitTests/ContractAccountantTask85Tests.cs`: 24 unit case.
- `tests/IntegrationTests/ContractAccountantTask85PostgresTests.cs`: 5 test HTTP/PostgreSQL và fixture riêng.
- `tests/UnitTests/Qtkd.UnitTests.csproj`, `tests/IntegrationTests/Qtkd.IntegrationTests.csproj`: link helper test dùng chung.
- `docs/sprint-3/task85-accountant-assignment-api-guide.md`: tài liệu này.

Excel là file untracked có sẵn lúc bắt đầu và không được sửa. Không commit, push, merge hoặc chuyển nhánh.
