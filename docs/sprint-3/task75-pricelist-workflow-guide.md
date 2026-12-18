# TASK-75 — Tích hợp bảng giá với Workflow

Ngày bàn giao: 18/12/2026. Nhánh: `Huy`.

## Yêu cầu và phạm vi

Nguồn: `docs/sprint-3/Nhom3_SprintPlan (2).xlsx`, sheet **Sprint Backlog**, dòng **79**, cột D/E/L. TASK-75 giao cho Huy: cài `IWorkflowSubject` cho bảng giá; dùng Workflow Engine Sprint 2; seed luồng Quản lý Kinh doanh → Ban Giám đốc theo vai trò/phòng ban; nhận Approved, Rejected hoặc yêu cầu chỉnh sửa; Rejected được sửa/gửi lại theo PRC-06. Phụ thuộc TASK-69 của Hoàng chưa merge.

Đã hoàn thiện phần workflow độc lập trên entity/schema TASK-68 đang có: gửi duyệt, chạy hai bước bằng engine thật, đồng bộ kết quả, gửi lại sau từ chối/chỉnh sửa, timeline/inbox và transaction nguyên tử. Không tạo mock production, không thêm entity/migration/schema bảng giá, không triển khai CRUD/validation từng dòng thay TASK-69, không sửa Frontend. Không triển khai job Effective/Expired TASK-76 hoặc versioning TASK-72.

**Phần còn chờ TASK-69:** chưa kiểm thử chuỗi tạo/sửa bảng giá qua API của TASK-69 rồi gửi duyệt. Các test TASK-75 tạo/chỉnh dữ liệu chuẩn bị trực tiếp trong database test, sau đó gọi HTTP và engine thật. Không có endpoint sửa/tạo bảng giá thay thế trong TASK-75. Vì model TASK-68 đã tồn tại, không cần dựng adapter trả dữ liệu giả hoặc chặn toàn bộ workflow để chờ CRUD.

## Luồng và phân tách trách nhiệm

1. `PriceListWorkflowController` nhận yêu cầu gửi duyệt; service kiểm tra người gọi hiện tại và quyền `pricing.manage` từ database.
2. `PriceListWorkflowService` chạy trong unit of work dùng chung; gọi `IWorkflowSubmissionClient` hiện có để chọn definition, resolve người duyệt, tạo instance/step/history/idempotency.
3. `PriceListWorkflowSubject : IWorkflowSubject` kiểm tra trạng thái sẵn sàng và chuyển bảng giá sang Submitted. Nếu không hợp lệ hoặc lưu thất bại, rollback cả workflow đã tạo và idempotency.
4. Người duyệt thao tác qua API Workflow hiện có. `WorkflowDecisionService` gọi adapter subject khi có kết quả cuối; Contract/Addendum vẫn dùng adapter `IContractStatusSyncService` cũ.
5. Workflow, Contract và Pricing tham gia cùng connection/transaction PostgreSQL qua `WorkflowDecisionUnitOfWork`. Bảng giá lưu thất bại sau `SaveChanges` vẫn rollback quyết định và lịch sử workflow.

`IWorkflowSubject` chưa tồn tại trong nhánh lúc bắt đầu; TASK-75 thêm interface dùng chung ở BuildingBlocks với `EntityType`, `MarkSubmittedAsync` và `ApplyOutcomeAsync`. Đây là adapter nghiệp vụ, không phải engine thứ hai. Không sao chép code gửi/duyệt hợp đồng hoặc thêm controller duyệt riêng cho bảng giá.

`WorkflowSubmissionService` được điều chỉnh để tham gia transaction do caller sở hữu khi đã có, vẫn giữ advisory lock cho key/hồ sơ. Các caller cũ không có transaction ngoài vẫn dùng transaction riêng như trước. Tên interface `IWorkflowDecisionUnitOfWork` được giữ để tương thích; nay được dùng cho cả gửi và quyết định của bảng giá.

## Quy trình seed

Definition: **PRICELIST_APPROVAL**, entity type **PriceList**, version **1**, active.

| Bước | Vai trò | Phòng ban | Người cụ thể |
| --- | --- | --- | --- |
| 1 — Quản lý Kinh doanh | MANAGER | KD | Resolver TASK-67 chọn theo cơ chế engine hiện có |
| 2 — Ban Giám đốc | DIRECTOR | BGD | Resolver chọn khi tạo/kích hoạt bước |

Seed không gán cố định user; tái sử dụng vai trò/phòng ban và người dùng Sprint 2. Có hai Quản lý Kinh doanh mẫu nên không giả định bước 1 luôn thuộc một user cụ thể. Khi sang bước 2, engine resolve lại người duyệt từ version definition đã đóng băng cho instance.

Seed idempotent: không tạo thêm nếu đã có workflow PriceList active, hoặc bản seed `PRICELIST_APPROVAL` version 1 đã tồn tại. Không sửa definition tùy chỉnh/đang dùng hoặc tự bật lại bản seed đã bị tắt. Development dùng cơ chế migrate/seed startup sẵn có. Môi trường khác cần seed/cấu hình qua quy trình hiện hành của nhóm; không có migration mới cho TASK-75.

## API gửi duyệt

```text
POST /api/v1/pricing/price-lists/{id}/submit
Authorization: Bearer <JWT>
Idempotency-Key: <key tối đa 100 ký tự, nên gửi>
Content-Type: application/json
```

```json
{
  "comment": "Đề nghị duyệt bảng giá của hợp đồng"
}
```

Comment tùy chọn, tối đa 1000 ký tự theo engine. Không nhận ID người gửi từ client. Quyền gửi là `pricing.manage`; tài khoản và phòng ban phải đang hoạt động. ADMIN không bỏ qua kiểm tra quyền trong database. Không tự cấp thêm quyền cho STAFF trong TASK-75. Quản lý Kinh doanh mẫu đã có quyền; nếu TASK-69 cho nhân viên Kinh doanh thao tác, nhóm cần thống nhất việc cấp quyền tương ứng khi merge.

Thành công **200**, trả đúng `WorkflowSubmissionResult` dùng chung:

```json
{
  "workflowInstanceId": "<UUID>",
  "currentStepOrder": 1,
  "currentAssigneeUserId": "<UUID người được giao>",
  "status": "Running",
  "isIdempotentReplay": false
}
```

`status` ở đây là trạng thái workflow, không phải trạng thái PriceList. Idempotency trả lại phản hồi đã lưu; replay sau khi duyệt xong có thể vẫn chứa `Running` của phản hồi gửi ban đầu. Nó không tạo run mới hoặc đưa bảng giá Approved về Submitted. Dùng timeline để xem tiến độ mới nhất.

Gửi lại sau từ chối/chỉnh sửa phải dùng **key mới**. Cùng key trong thời hạn cache 24 giờ trả lại run cũ theo engine. Cùng key cho hồ sơ khác trả 409. Không có key vẫn được gửi, nhưng không có phản hồi replay; engine vẫn chặn nhiều run Running cho cùng hồ sơ.

Điều kiện sẵn sàng trong subject:

- PriceList tồn tại, trạng thái **Draft** hoặc **Rejected**.
- `IsUsed = false`; bảng đã dùng phải đi theo quy trình version mới, TASK-75 không tạo version.
- Hợp đồng tồn tại và trạng thái **Approved** hoặc **Active**.
- `ValidFrom <= ValidTo`, có ít nhất một dòng giá.

Đây là kiểm tra tại thời điểm gửi, không thay validation CRUD từng dòng của TASK-69. Không tự chọn/đổi đơn giá hoặc ngày hiệu lực.

## API duyệt và tra cứu được tái sử dụng

```text
GET  /api/v1/workflow/inbox?entityType=PriceList
GET  /api/v1/workflow/PriceList/{priceListId}/timeline
POST /api/v1/workflow/{workflowInstanceId}/approve
POST /api/v1/workflow/{workflowInstanceId}/reject
POST /api/v1/workflow/{workflowInstanceId}/request-revision
```

Body quyết định:

```json
{
  "stepInstanceId": "<UUID bước Pending hiện tại>",
  "comment": "Lý do hoặc ý kiến"
}
```

`reject`/`request-revision` bắt buộc lý do. Chỉ người được giao đích danh ở bước Pending hiện tại được thao tác, không có bypass ADMIN. Kiểm tra active user, thứ tự bước, optimistic concurrency và hủy các bước còn lại kế thừa engine. Không thêm API duyệt riêng trong Pricing.

Inbox được bổ sung batch lookup PriceList → Contract → Customer từ model đã migrate để hiển thị mã bảng giá và hợp đồng chính xác. Không lấy metadata của entity khác nếu vô tình trùng UUID. Không thay quyền/timeline API cũ; trong nhánh hiện tại endpoint timeline vẫn giữ chính sách truy cập đã có của engine, không bổ sung phân quyền đọc ngoài phạm vi TASK-75.

## Ánh xạ trạng thái và audit

| Hành động/kết quả engine | Trạng thái PriceList |
| --- | --- |
| Gửi mới hoặc gửi lại hợp lệ | Submitted |
| Approve bước 1 | Giữ Submitted, bước 2 được kích hoạt |
| Hoàn tất Approved | Approved |
| Rejected | Rejected |
| RevisionRequested | Rejected để được sửa theo PRC-06 |

**Điểm nhóm trưởng cần thống nhất với TASK-69/77:** workflow vẫn phân biệt `Rejected` và `RevisionRequested` trong instance, action và history. Cả hai đưa **bảng giá về Rejected**, vì acceptance TASK-69 chỉ cho sửa Draft/Rejected. Enum PriceListStatus.RevisionRequested có sẵn từ trước nhưng TASK-75 không phát sinh trạng thái này. Nếu nhóm muốn dùng trạng thái PriceList riêng cho yêu cầu chỉnh sửa, phải đổi đồng thời quy tắc sửa/gửi lại của TASK-69 và test; không chỉ đổi một mapping.

Khi Submitted, xóa lý do cũ; khi Approved, xóa lý do; khi từ chối/chỉnh sửa, lưu `RejectionReason`. Cột hiện có dài 500 ký tự nên bản tóm tắt được cắt ở 500; toàn bộ comment tối đa 1000 ký tự giữ trong WorkflowHistory. `UpdatedBy` là người gửi/người quyết định; timestamp cập nhật do `ModuleDbContext` quản lý. Lịch sử các run trước không bị xóa khi gửi lại.

Chỉ nhận kết quả khi PriceList còn Submitted; callback sai entity/outcome hoặc thiếu lý do bị từ chối. Approved không tự thành Effective dù đã tới ngày hiệu lực: phần đó chờ TASK-76.

## Mã lỗi

| HTTP | Trường hợp |
| --- | --- |
| 400 | ID rỗng, key/comment quá dài, body/ngày không parse được; quyết định thiếu lý do/step |
| 401 | Chưa đăng nhập hoặc ID người gọi không hợp lệ |
| 403 | Thiếu `pricing.manage`, người/phòng bị khóa; duyệt sai assignee |
| 404 | Không có bảng giá hoặc workflow/bước được yêu cầu |
| 409 | Trạng thái không cho gửi, đã dùng, workflow đang chạy, key xung đột, stale update/bước đã xử lý |
| 422 | Không có definition active/người duyệt phù hợp; hợp đồng chưa duyệt, ngày hiệu lực sai hoặc chưa có dòng giá |
| 500 | Lỗi bất ngờ; transaction phải rollback cả workflow và bảng giá |

Giữ ProblemDetails của hệ thống. Không báo dependency TASK-69 giả khi thực tế đã có PriceList hợp lệ: phần gửi/duyệt sử dụng schema TASK-68 thật và có thể hoạt động độc lập.

## Lưu ý khi nhóm trưởng merge TASK-69

1. Giữ entity/schema TASK-68 và `PricingDbContext` làm nguồn dữ liệu chung; TASK-75 không có schema/migration riêng. Không tạo bản sao PriceList trong module Workflow.
2. Nối API tạo/sửa/dòng giá của TASK-69 vào cùng bản ghi. Chặn sửa/xóa khi Submitted/Approved/Effective và chỉ cho sửa Draft/Rejected theo PRC-06; tái sử dụng `RowVersion`/xmin để một request sửa đã đọc Draft từ trước không ghi đè kết quả gửi duyệt vừa commit.
3. Thống nhất route gửi duyệt ở trên; tránh hai endpoint cùng gửi hoặc hai implementation xử lý submit. TASK-69/77 gọi `PriceListWorkflowService` hoặc endpoint này, không sao chép submit hợp đồng.
4. Giữ đăng ký `IWorkflowSubject` cho PriceList. `WorkflowDecisionService` giữ fallback Contracts/Addendum cũ; khi bổ sung subject khác về sau, unit of work cũng phải enlist DbContext tương ứng để rollback nghiệp vụ cùng engine.
5. Giữ Workflow/Contracts/Pricing cùng database ở composition root. Không bắt đầu transaction lồng bên trong engine khi caller đã có transaction. Advisory locks cho idempotency/hồ sơ được giữ tới commit ngoài cùng.
6. Xác nhận quyền `pricing.manage` phù hợp với actor TASK-69; endpoint submit đang kiểm tra quyền hiện tại trong database, không chỉ claim. Xác nhận luôn có MANAGER/KD và DIRECTOR/BGD active để resolver chạy.
7. Test lại chuỗi CRUD thật: tạo bảng giá/dòng giá bằng TASK-69 → gửi → reject/request-revision → sửa qua TASK-69 → gửi với key mới → duyệt hai cấp; kiểm tra đồng thời sửa/gửi/duyệt và xóa khi Submitted. Các bước CRUD này chưa được xác nhận ở nhánh hiện tại.

Điểm dễ xung đột: `PricingModuleExtensions.cs`, csproj Pricing, `QtkdDataSeeder.cs`, engine submission/decision và `WorkflowDecisionUnitOfWork.cs`. Không commit/merge tự động trong lần bàn giao này.

## Kiểm thử thực tế

Môi trường: .NET SDK 10.0.300, PostgreSQL 18.6 cục bộ. Mỗi fixture tạo database ngẫu nhiên riêng và xóa sau test; không chỉnh `qtkd_db`.

| Kiểm tra | Kết quả |
| --- | --- |
| Build toàn solution | Pass, 0 lỗi; 6 cảnh báo NU1903 cho dependency `Microsoft.Bcl.Cryptography` 10.0.2 hiện có |
| Unit test TASK-75 | 24/24 pass |
| Toàn bộ unit test | 425/425 pass |
| HTTP/PostgreSQL TASK-75 | 8/8 pass, engine và PriceList persistence thật |
| Hồi quy Workflow/PostgreSQL và schema TASK-68 | 46/47 pass; 1 fixture nâng cấp schema lịch sử lỗi 42P01 như mô tả bên dưới |
| `git diff --check` | Pass |

Test TASK-75 phủ seed hai cấp/idempotence, quyền gửi và assignee, inbox summary/timeline, hai bước approve, reject/request-revision bắt buộc lý do, lưu đầy đủ comment, gửi lại sau chuẩn bị sửa dữ liệu, replay sau approval, cạnh tranh cùng/khác key, rollback sau PriceList SaveChanges cả lúc gửi và kết thúc duyệt, không để workflow/key mồ côi khi bảng giá không hợp lệ.

Hai test hồi quy cũ tạo definition PriceList active được cập nhật **setup trong database test riêng** để tắt definition seed trước khi cài definition của tình huống kiểm thử; không nới unique constraint hoặc hành vi API.

Một lỗi fixture cũ đã phát hiện: `WorkflowDecisionPostgresTests.MigrationUpgradesExistingPendingData_AndPermitsCancelledWithoutLosingRows` migrate database tới `20261202124823_HardenWorkflowSchemaConstraints`, rồi gọi seeder hiện tại có phần danh mục TASK-68. Schema cũ chưa có `public.units_of_measure`, nên lỗi **42P01** trước bước kiểm tra upgrade. TASK-75 không sửa migration/seeder danh mục hoặc fixture nâng cấp cũ này; nhóm cần điều chỉnh cách chuẩn bị seed tương thích schema lịch sử. Các test TASK-75 migrate tới bản mới nhất và kiểm tra không pending model/migration đã pass.

Chưa chạy toàn bộ integration suite hoặc UI. Chưa chạy CRUD TASK-69 vì chưa merge. Nhánh InMemory có sẵn trong unit of work chỉ phục vụ test và không bảo đảm rollback; bằng chứng transaction TASK-75 lấy từ PostgreSQL thật.

Chạy lại:

```powershell
dotnet restore QtkdSolution.sln
dotnet build QtkdSolution.sln --no-restore -m:1
dotnet test tests/UnitTests/Qtkd.UnitTests.csproj --no-build --no-restore
$env:TASK75_POSTGRES_CONNECTION = '<connection PostgreSQL có quyền CREATE DATABASE>'
dotnet test tests/IntegrationTests/Qtkd.IntegrationTests.csproj --no-build --no-restore --filter FullyQualifiedName~PriceListWorkflowTask75PostgresTests
$env:TASK43_POSTGRES_CONNECTION = $env:TASK75_POSTGRES_CONNECTION
dotnet test tests/IntegrationTests/Qtkd.IntegrationTests.csproj --no-build --no-restore --filter 'FullyQualifiedName~PriceListWorkflowTask75PostgresTests|FullyQualifiedName~WorkflowSubmissionPostgresTests|FullyQualifiedName~WorkflowDecisionPostgresTests|FullyQualifiedName~WorkflowInboxPostgresTests|FullyQualifiedName~WorkflowConfigurationPostgresTests|FullyQualifiedName~PricingSchemaAndSeedTests'
Remove-Item Env:TASK75_POSTGRES_CONNECTION
Remove-Item Env:TASK43_POSTGRES_CONNECTION
git diff --check
```

Không có biến môi trường thì test PostgreSQL được skip. TASK-75 dùng database `qtkd_task75_test_<UUID>`; fixture Workflow cũ dùng prefix riêng. Không tạo mock production; interceptor lỗi chỉ được đăng ký trong test.

## File thay đổi

- `src/BuildingBlocks/Workflow/IWorkflowSubject.cs`: adapter nghiệp vụ chung.
- `src/BuildingBlocks/Workflow/WorkflowDecisionUnitOfWork.cs`: cập nhật mô tả boundary dùng chung.
- `src/Modules/Pricing/Workflow/PriceListWorkflowSubject.cs`: trạng thái bảng giá/kết quả engine.
- `src/Modules/Pricing/Workflow/PriceListWorkflowService.cs`: gửi duyệt bằng client và transaction hiện có.
- `src/Modules/Pricing/Controllers/PriceListWorkflowController.cs`: endpoint gửi duyệt.
- `src/Modules/Pricing/Extensions/PricingModuleExtensions.cs`: DI subject/service.
- `src/Modules/Pricing/Qtkd.Modules.Pricing.csproj`: tham chiếu Identity/Contracts hiện có.
- `src/Modules/Workflow/Services/WorkflowSubmissionService.cs`: hỗ trợ transaction ngoài, giữ locks.
- `src/Modules/Workflow/Services/WorkflowDecisionService.cs`: gọi subject được đăng ký, giữ adapter Contract/Addendum.
- `src/Api/Persistence/WorkflowDecisionUnitOfWork.cs`: enlist Pricing cùng transaction.
- `src/Api/Persistence/WorkflowDocumentSummaryLookup.cs`: summary PriceList cho inbox.
- `src/Api/Persistence/QtkdDataSeeder.cs`: seed PRICELIST_APPROVAL hai cấp.
- `tests/UnitTests/PriceListWorkflowTask75Tests.cs`: 24 ca unit.
- `tests/IntegrationTests/PriceListWorkflowTask75PostgresTests.cs`: 8 ca và fixture PostgreSQL thật.
- `tests/IntegrationTests/WorkflowConfigurationPostgresTests.cs`, `WorkflowSubmissionPostgresTests.cs`: setup thích ứng seed TASK-75.
- `docs/sprint-3/task75-pricelist-workflow-guide.md`: tài liệu này.

Giữ nhánh `Huy`; không commit, push, merge hoặc chuyển nhánh. Excel là file untracked có sẵn và không được chỉnh sửa.
