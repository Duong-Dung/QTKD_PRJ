# TASK-82 — API tạo kỳ, chốt kỳ và mở khóa

Ngày bàn giao: 18/12/2026. Nhánh làm việc: `Huy`.

## Nguồn yêu cầu và phạm vi

Đã đọc `docs/sprint-3/Nhom3_SprintPlan (2).xlsx`, sheet **Sprint Backlog**, dòng **86**, cột D/E/L: TASK-82 giao cho Huy, phụ thuộc TASK-81 và TASK-78. Yêu cầu: Khai thác tạo kỳ nằm trong hiệu lực hợp đồng, không chồng kỳ; chốt kỳ ngăn thêm/sửa/xóa sản lượng; mở khóa cần `production.unlock`, lý do và nhật ký; không mở khi có bảng thanh toán đang hoạt động. Các ca bắt buộc kiểm thử gồm kỳ chồng nhau, kỳ không có sản lượng và mở khóa sai quyền.

Chỉ bổ sung API/nghiệp vụ TASK-82 và nối vào điểm kiểm tra kỳ của TASK-78. Không sửa Frontend, không làm TASK-81, không tạo entity/mapping/migration kỳ hoặc bảng thanh toán. Các snapshot trong `Periods/` là dữ liệu của tầng ứng dụng, không đăng ký vào EF model. Scaffold `ProductionPeriod` cũ không được dùng làm schema thay thế TASK-81.

## Trạng thái và phần chờ tích hợp

**Phần độc lập đã hoàn thành; chưa đủ điều kiện nghiệm thu tích hợp toàn bộ TASK-82.** Trong nhánh hiện tại chưa có schema `billing_periods`, nhật ký mở khóa và EXCLUDE USING gist của TASK-81; cũng chưa có persistence bảng thanh toán thật để kiểm tra mở khóa.

| Thành phần | Trạng thái |
| --- | --- |
| API, validation, phân quyền và chuyển Open/Closed | Đã có service/controller và test |
| Audit người/thời điểm/lý do/snapshot trước-sau | Service tạo dữ liệu audit; yêu cầu lưu cùng trạng thái qua port |
| Chặn ghi sản lượng TASK-78 sau chốt | Đã nối `ProductionPeriodRecordGuard` vào `IProductionPeriodGuard` |
| Lưu kỳ/audit bền vững và EXCLUDE chống chồng trên PostgreSQL | Chờ schema TASK-81 và adapter |
| Kiểm tra bảng thanh toán chưa bị hủy | Chờ adapter dữ liệu thanh toán thật |

Runtime mặc định dùng `UnavailableProductionPeriodStore`: thao tác cần đọc/ghi kỳ trả **409**, detail bắt đầu `PRODUCTION_PERIOD_DEPENDENCY_NOT_READY`. Ghi sản lượng TASK-78 cũng tiếp tục bị chặn khi thiếu storage thật; không tự mở quyền ghi vì không đọc được trạng thái kỳ.

Nếu chỉ nối storage kỳ mà chưa có adapter thanh toán, tạo/chốt/đọc kỳ và guard có thể hoạt động, nhưng mở khóa trả **409** với `PRODUCTION_PAYMENT_DEPENDENCY_NOT_READY`. Không được coi thiếu bảng/kết nối lỗi là không có bảng thanh toán.

Adapter storage và payment dùng trong test nằm hoàn toàn dưới `tests/`, không được đăng ký trong runtime. Chưa có audit bền vững hay kỳ thật được tạo bởi lần triển khai này.

## API và quyền

Base path:

```text
/api/v1/production/contracts/{contractId}/periods
```

| Method | Đường dẫn | Kết quả thành công khi có đủ adapter |
| --- | --- | --- |
| GET | base path | 200, danh sách kỳ, sắp theo ngày bắt đầu/ID |
| POST | base path | 201, kỳ Open; Location trỏ danh sách kỳ hợp đồng |
| POST | `/{periodId}/close` | 200, kỳ Closed |
| POST | `/{periodId}/unlock` | 200, kỳ Open sau kiểm tra thanh toán và ghi nhật ký |

Tất cả endpoint yêu cầu JWT. ID người thao tác lấy từ JWT; quyền, phòng ban và trạng thái người dùng được kiểm tra từ database hiện tại, không tin riêng claim quyền trong token.

- **Đọc/tạo/chốt:** người dùng và phòng ban đang hoạt động, phòng **KT**, có quyền **production.manage**. ADMIN ở phòng khác cũng không được bỏ qua điều kiện Khai thác.
- **Mở khóa:** người dùng và phòng ban đang hoạt động, có quyền **production.unlock**. Theo mô tả Excel, mở khóa kiểm tra quyền riêng, không bắt buộc thuộc KT hoặc có `production.manage`. Người chỉ có quyền quản lý sản lượng không được mở khóa.
- Seed bổ sung `production.unlock`; cơ chế ADMIN nhận toàn bộ quyền hiện có sẽ cấp quyền này cho ADMIN. Không tự cấp cho STAFF/MANAGER. Nhóm triển khai cần cấp thêm cho vai trò được chỉ định nếu có yêu cầu nghiệp vụ.

POST tạo kỳ:

```json
{
  "from": "2026-12-01",
  "to": "2026-12-31"
}
```

POST chốt không cần body. POST mở khóa:

```json
{
  "reason": "Khách hàng xác nhận cần điều chỉnh sản lượng ngày 18/12"
}
```

DTO trả về gồm `id`, `contractId`, `from`, `to`, `status` (`Open`/`Closed`), `createdBy`, `createdAt`, `closedBy`, `closedAt`, `updatedBy`, `updatedAt`. Thời điểm lấy từ `TimeProvider`, UTC; client không được cung cấp người thực hiện hoặc thời điểm audit.

Swagger kế thừa `/swagger`, OpenAPI `/swagger/v1/swagger.json`; không chỉnh giao diện của TASK-83.

## Quy tắc và lỗi

- Ngày dùng `DateOnly`, bao gồm cả hai đầu mút. Thiếu ngày, `from > to`, ngày ngoài hiệu lực hợp đồng hoặc GUID hợp đồng rỗng trả **400**. Hợp đồng không tồn tại trả **404** khi tạo/đọc danh sách. TASK-82 kiểm tra khoảng hiệu lực, không tự thêm điều kiện hợp đồng phải Active; nghiệp vụ nhập sản lượng TASK-78 vẫn giữ điều kiện Active của nó.
- Hai kỳ của cùng hợp đồng chồng nếu `existing.From <= new.To && new.From <= existing.To`, bất kể Open/Closed. Trùng đúng một ngày cũng trả **409** `PRODUCTION_PERIOD_OVERLAP`. Kỳ kết thúc ngày 10 và kỳ mới bắt đầu ngày 11 được phép. Khác hợp đồng được trùng ngày.
- Chỉ chốt kỳ Open. Kỳ không có bản ghi sản lượng đúng hợp đồng và nằm trong khoảng ngày trả **409** `PRODUCTION_PERIOD_EMPTY`. Quy ước cho ca nghiệm thu “không có sản lượng” là không có bản ghi; một bản ghi số lượng 0 vẫn hợp lệ theo TASK-78 và được tính là có bản ghi.
- Chốt thành công ghi người chốt/thời điểm, người cập nhật/thời điểm; phát sinh audit `Closed`. Chốt lại kỳ Closed trả **409**.
- Mở khóa chỉ áp dụng cho Closed; lý do bắt buộc, không chỉ khoảng trắng, tối đa 1000 ký tự; trim trước khi ghi. Sai dữ liệu trả **400**. Sai quyền trả **403**. Kỳ thuộc hợp đồng khác hoặc không tồn tại trả **404**.
- Có bảng thanh toán đang hoạt động trả **409**. Khi nối schema TASK-87 cần kiểm tra mọi bảng chưa bị hủy, không chỉ Submitted/Approved. Sau mở khóa, trạng thái Open, xóa trường người/thời điểm chốt hiện tại; audit `Unlocked` giữ snapshot cũ chứa thông tin chốt trước đó, lý do và người/thời điểm mở.
- Guard TASK-78 từ chối **409** `PRODUCTION_PERIOD_CLOSED` khi bất kỳ vị trí nguồn/đích nào thuộc kỳ Closed. Bao gồm tạo, xóa, đổi ngày hoặc đổi hợp đồng. Ngày chưa thuộc kỳ nào được phép ghi **sau khi có storage thật và kiểm tra thành công**; không tự tạo kỳ.
- Chưa đăng nhập trả **401**. Lỗi validation/nghiệp vụ đi qua ProblemDetails hiện có. Lỗi storage/audit bất ngờ không bị nuốt thành thành công; không trả 2xx khi audit chưa được lưu.

## Hợp đồng tích hợp cho nhóm trưởng

### Storage TASK-81

`IProductionPeriodStore.AcquireAsync(contractIds, ct)` trả một `IProductionPeriodSession`. Session cung cấp:

- `ListAsync(contractId)` trả đúng các kỳ của hợp đồng được khóa.
- `SaveAsync(period, audit)` lưu trạng thái **và** audit nguyên tử; thất bại phần audit phải rollback trạng thái. Create cũng có audit `Created`. Có thể ánh xạ thông tin tạo/chốt vào entity chuẩn và audit chung, riêng `Unlocked` bắt buộc vào nhật ký mở khóa của TASK-81. Không bỏ lý do hay thông tin actor/thời điểm.
- Dispose session giải phóng lease; không được giải phóng khóa ngay sau khi đọc trạng thái.

Adapter phải sử dụng khóa liên tiến trình theo hợp đồng; lấy nhiều khóa theo thứ tự GUID ổn định. Cùng giao thức khóa phải được dùng bởi tạo/chốt/mở khóa kỳ, ghi sản lượng và tạo/hủy bảng thanh toán. Không chỉ dùng `SemaphoreSlim` trong API vì có thể chạy nhiều instance.

`ProductionPeriodRecordGuard` đã sắp thứ tự và truyền hợp đồng nguồn/đích tới store. Service TASK-78 giữ lease tới sau `ProductionDbContext.SaveChangesAsync`; vì vậy adapter phải giữ được khóa qua thao tác của DbContext này. Nếu adapter dùng transaction riêng rồi kết thúc trước khi ghi sản lượng thì vẫn còn race. Có thể chọn khóa session PostgreSQL giữ tới dispose, hoặc thiết kế unit of work chia sẻ connection/transaction đúng cách khi tích hợp; lần này không áp đặt triển khai schema cho TASK-81.

Service kiểm tra chồng kỳ dưới lease; adapter vẫn phải dựa vào ràng buộc EXCLUDE USING gist do TASK-81 cung cấp để bảo vệ dữ liệu ở database. Chuyển lỗi exclusion/concurrency thành `ConflictException` (**409**). Schema ngày phải đồng nhất quy ước hai đầu mút bao gồm; cần chú ý phép chuyển `daterange` khi nối EXCLUDE.

### Kiểm tra bảng thanh toán

`IProductionPeriodPaymentGuard.EnsureCanUnlockAsync(contractId, periodId, ct)` chạy khi lease hợp đồng còn được giữ. Adapter phải trả 409 khi có bảng thanh toán chưa bị hủy và cũng phối hợp với khóa lúc tạo bảng thanh toán, tránh tình huống kiểm tra xong thì yêu cầu khác tạo bảng. Chỉ đọc một cờ rồi bỏ khóa không đáp ứng điều kiện này.

Sau khi adapter thật đã được triển khai trên schema chuẩn, đăng ký `IProductionPeriodStore` và `IProductionPeriodPaymentGuard` trong DI thay các implementation `Unavailable...`. Giữ `ProductionPeriodRecordGuard` làm `IProductionPeriodGuard`; không đăng ký adapter cho phép mọi thao tác để vượt qua phụ thuộc. Tên class adapter thật do người tích hợp lựa chọn, hiện chưa tồn tại trong nhánh.

### Thứ tự merge và kiểm tra sau tích hợp

1. TASK-78 phải có trước: module, schema sản lượng, quyền `production.manage` và hợp đồng lease đã được dùng lại.
2. Merge TASK-81 theo phạm vi của Hiệu; xác nhận entity/migration kỳ, nhật ký và chống chồng. TASK-82 không có migration mới nên không có snapshot EF riêng cần hòa giải.
3. Nối adapter storage, kiểm tra trạng thái + nhật ký rollback cùng transaction; xác nhận kiểu trạng thái Open/Closed, tên cột và metadata audit.
4. Khi có persistence thanh toán, nối adapter payment và dùng chung giao thức khóa với tạo bảng thanh toán. Trước bước này, giữ mở khóa ở trạng thái bị chặn 409.
5. Chạy lại test bên dưới và bổ sung integration test thật cho schema TASK-81: EXCLUDE ở hai request tạo kỳ cạnh tranh, rollback audit ở PostgreSQL, ghi/chốt kỳ giữa hai API instance, tạo thanh toán/mở khóa cạnh tranh, chỉ bảng Cancelled mới cho phép mở khóa.

Điểm có thể xung đột merge: `ProductionModuleExtensions.cs` (DI), `QtkdDataSeeder.cs` (quyền), hai csproj test (link helper). Không sửa code TASK-78 service/controller/DTO, không sửa migration, không sửa Frontend. Tài liệu TASK-78 cũ mô tả fallback trước TASK-82; binding guard hiện được thay bằng guard mới trong tài liệu này.

## Kiểm thử thực tế

Môi trường: .NET SDK 10.0.300; PostgreSQL 18.6 cục bộ. Không cần Docker cho các test PostgreSQL bổ sung.

| Kiểm tra | Kết quả |
| --- | --- |
| `dotnet build QtkdSolution.sln --no-restore -m:1` | Pass, 0 errors; 4 cảnh báo NU1903 của `Microsoft.Bcl.Cryptography` 10.0.2 hiện có |
| Unit test TASK-82 | 27/27 pass |
| Toàn bộ unit test | 377/377 pass, gồm hồi quy TASK-78 |
| HTTP/PostgreSQL TASK-82 | 4/4 pass |
| Lần chạy tích hợp cuối: TASK-82 + HTTP/PostgreSQL TASK-78 + schema/seed TASK-68 | 10/10 pass: 4 TASK-82, 2 TASK-78, 4 TASK-68 |
| `git diff --check` | Pass |

Test mới bao gồm validation/ngày, trùng đầu mút, khác hợp đồng, kỳ rỗng, sai trạng thái, sai quyền, thiếu lý do, bảng thanh toán active/không xác định, audit thất bại, nguồn/đích khóa và thiếu dependency. Test HTTP kiểm tra JWT/Swagger/ProblemDetails, chuỗi tạo kỳ → nhập sản lượng TASK-78 → chốt → chặn ghi → mở khóa → cho ghi lại.

**Giới hạn bằng chứng:** dữ liệu người dùng/quyền/hợp đồng/bảng giá/sản lượng được lưu trên PostgreSQL thật trong database ngẫu nhiên `qtkd_task82_test_<UUID>`. Snapshot kỳ/audit và dữ liệu có bảng thanh toán hay không dùng adapter dành cho test trong bộ nhớ. Test concurrency giữ advisory lock PostgreSQL, tạm dừng đúng trước `SaveChangesAsync` của TASK-78, xác nhận kết nối khác không lấy được khóa và yêu cầu chốt đợi ghi hoàn tất. Kết quả này chứng minh luồng service/lease và tái sử dụng TASK-78; chưa chứng minh storage kỳ/audit/payment thật hoặc chống chồng bằng EXCLUDE của TASK-81. Không chạy toàn bộ integration suite; không chạy lại các test seed cũ trỏ trực tiếp `qtkd_db`.

Chạy lại:

```powershell
dotnet build QtkdSolution.sln --no-restore -m:1
dotnet test tests/UnitTests/Qtkd.UnitTests.csproj --no-build --no-restore
$env:TASK82_POSTGRES_CONNECTION = '<connection PostgreSQL có quyền CREATE DATABASE>'
dotnet test tests/IntegrationTests/Qtkd.IntegrationTests.csproj --no-build --no-restore --filter FullyQualifiedName~ProductionTask82PostgresTests
# Hồi quy TASK-78 và TASK-68:
$env:TASK78_POSTGRES_CONNECTION = $env:TASK82_POSTGRES_CONNECTION
dotnet test tests/IntegrationTests/Qtkd.IntegrationTests.csproj --no-build --no-restore --filter 'FullyQualifiedName~ProductionTask82PostgresTests|FullyQualifiedName~ProductionTask78PostgresTests|FullyQualifiedName~PricingSchemaAndSeedTests'
Remove-Item Env:TASK82_POSTGRES_CONNECTION
Remove-Item Env:TASK78_POSTGRES_CONNECTION
git diff --check
```

Fixture tự tạo và chỉ xóa database test có tên ngẫu nhiên của nó. Không có biến môi trường thì test PostgreSQL được skip. Không áp migration hay chỉnh dữ liệu vào `qtkd_db` trong lần làm TASK-82.

## File thay đổi

- `src/Modules/Production/Controllers/ProductionPeriodsController.cs`: endpoint đọc/tạo/chốt/mở khóa.
- `src/Modules/Production/DTOs/ProductionPeriodDtos.cs`: request và response.
- `src/Modules/Production/Periods/ProductionPeriodPorts.cs`: snapshot/audit/port storage và payment; fallback 409.
- `src/Modules/Production/Periods/ProductionPeriodAccess.cs`: phân quyền hiện tại từ database.
- `src/Modules/Production/Periods/ProductionPeriodService.cs`: validation, chuyển trạng thái và audit.
- `src/Modules/Production/Periods/ProductionPeriodRecordGuard.cs`: nối khóa kỳ vào TASK-78.
- `src/Modules/Production/Extensions/ProductionModuleExtensions.cs`: đăng ký DI.
- `src/Api/Persistence/QtkdDataSeeder.cs`: thêm `production.unlock`.
- `tests/Shared/Task82TestAdapters.cs`: storage/payment test-only, khóa và lỗi audit giả lập.
- `tests/UnitTests/ProductionTask82Tests.cs`: 27 ca unit test.
- `tests/IntegrationTests/ProductionTask82PostgresTests.cs`: 4 ca HTTP/PostgreSQL.
- `tests/UnitTests/Qtkd.UnitTests.csproj` và `tests/IntegrationTests/Qtkd.IntegrationTests.csproj`: link helper dùng chung, không thêm package.
- `docs/sprint-3/task82-production-period-api-guide.md`: tài liệu này.

File Excel là untracked có sẵn lúc bắt đầu, không chỉnh sửa. Không commit, push, merge hay chuyển nhánh.
