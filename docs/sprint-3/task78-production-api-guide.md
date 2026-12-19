# TASK-78 — API sản lượng

Ngày kiểm tra: 18/12/2026. Nhánh: `Huy`.

## Phạm vi và trạng thái bàn giao

Nguồn phân công thực tế trong workspace: `docs/sprint-3/Nhom3_SprintPlan (2).xlsx`, sheet **Sprint Backlog**, dòng **82**, cột D/L; đối chiếu PB-24 ở sheet Product Backlog, dòng 29. Workspace không có file tên chính xác `Nhom3_SprintPlan.xlsx`.

Đã đọc các TASK của Huy: 75, 78, 82, 85, 91; chỉ triển khai phần độc lập của TASK-78. Có entity/migration, API CRUD, lọc theo hợp đồng và ngày, tổng theo dịch vụ/đơn vị, kiểm tra nghiệp vụ và quyền. Không sửa Frontend, không triển khai CSV (TASK-79), kỳ thanh toán (TASK-81/82), workflow hoặc thanh toán.

**Chưa đủ điều kiện nghiệm thu toàn bộ TASK-78:** repository chưa có `billing_periods` của TASK-81 và bộ kiểm tra khóa kỳ của TASK-82. Các yêu cầu ghi hợp lệ hiện trả **409** với thông điệp bắt đầu bằng `PRODUCTION_PERIOD_DEPENDENCY_NOT_READY`; đọc và tổng vẫn hoạt động. Không đăng ký adapter cho phép ghi khi chưa xác định được trạng thái kỳ. CRUD thành công và chặn kỳ đóng được kiểm tra bằng adapter chỉ có trong test, chưa chứng minh tích hợp với kỳ thanh toán thật.

## Tái sử dụng TASK-68 và code hiện có

- Dùng trực tiếp `ServiceCatalogItem`, `UnitOfMeasure`, `PriceList`, `PriceItem`, `PricingDbContext` và seed hiện có; không tạo danh mục hoặc logic bảng giá thứ hai.
- Kiểm tra cặp `ServiceCatalogItemId` / `UnitOfMeasureId` trong dòng giá có `PriceList.ContractId` khớp hợp đồng. Không yêu cầu trạng thái bảng giá Effective hoặc chọn đơn giá theo ngày: đó là phạm vi các TASK bảng giá/bộ tính thanh toán, không được bổ sung vào TASK-78.
- Dùng `ContractsDbContext` để kiểm tra hợp đồng, `IdentityDbContext` để kiểm tra quyền hiện tại, `ModuleDbContext` để ghi thời điểm và dùng `xmin` chống ghi đè đồng thời; trả lỗi theo ProblemDetails hiện có.
- Điều chỉnh scaffold `ProductionRecord` để có ngày phát sinh và ID dịch vụ/đơn vị. Bỏ ràng buộc bắt buộc vào `ProductionPeriod` cũ: scaffold này không có hợp đồng, không phải `billing_periods` theo TASK-81. Không tạo migration hoặc API quản lý kỳ. Các trường scaffold như nguồn, khách hàng và cờ đối soát vẫn giữ; không có nghiệp vụ đối soát mới.
- Production chuyển sang schema `public` và quy ước snake_case dùng chung; migration do `QtkdDbContext` quản lý giống TASK-68. Không tự chuyển dữ liệu từ schema `production` cũ nếu môi trường khác đã tự tạo schema đó.

## Schema và chạy API

Migration mới: `20261218090217_AddProductionRecordsTask78`. Chỉ tạo `public.production_records`, các chỉ mục và khóa ngoại sang hợp đồng, danh mục dịch vụ, đơn vị tính. Có `CHECK quantity >= 0`, `quantity numeric(18,4)`, `occurred_on date` và chỉ mục `(contract_id, occurred_on)`.

Migration TASK-68 đã có trong nhánh hiện tại; tài liệu `task68.md` mô tả trạng thái working tree cũ, không phản ánh việc merge nhánh chung hiện tại. Chưa xác minh migration TASK-68 đã được merge trên nhánh chung. Chuỗi migration hiện tại đã chạy sạch trên database test mới; model không còn pending changes.

```powershell
dotnet restore QtkdSolution.sln
dotnet build QtkdSolution.sln --no-restore -m:1
# Chỉ chạy với connection string của database đích đã lựa chọn:
dotnet ef database update --project src/Api --context QtkdDbContext
dotnet run --project src/Api
```

Development đã có cơ chế migrate/seed lúc startup, điều khiển bằng `Database:MigrateOnStartup` / `Database:SeedOnStartup`. Production cần chạy migration và cấp quyền theo quy trình triển khai hiện có. Không chạy `database update` vào `qtkd_db` trong lần bàn giao này. Swagger ở `/swagger`, OpenAPI ở `/swagger/v1/swagger.json`.

## Quyền truy cập

Tất cả endpoint bản ghi yêu cầu JWT hợp lệ. Service lấy ID người dùng từ JWT, kiểm tra trong database: người dùng hoạt động, phòng ban hoạt động có mã **KT**, và vai trò có quyền **production.manage**. Quyền claim trong JWT hoặc vai trò ADMIN không bỏ qua điều kiện phòng Khai thác. Kiểm tra áp dụng cả đọc danh sách, chi tiết và tổng.

Seed thêm quyền `production.manage`, gán cho STAFF/MANAGER và ADMIN theo cơ chế seed hiện có; service vẫn giới hạn phòng KT. Các vai trò này dùng chung giữa phòng ban, nên có quyền vai trò chưa đủ để truy cập. Tài khoản seed `nv_khaithac` có thể thử đọc/ghi trên Swagger sau khi seed. Không cần sửa hệ thống JWT.

## API

Base path: `/api/v1/production/records`.

| Method | Đường dẫn | Kết quả thành công |
| --- | --- | --- |
| GET | `?contractId={uuid}&from=2026-12-01&to=2026-12-31` | 200, danh sách bản ghi |
| GET | `/{id}` | 200, chi tiết |
| GET | `/totals?contractId={uuid}&from=2026-12-01&to=2026-12-31` | 200, tổng từng dịch vụ/đơn vị |
| POST | base path | 201, chi tiết và header Location, sau khi có adapter khóa kỳ thật |
| PUT | `/{id}` | 200, chi tiết, sau khi có adapter khóa kỳ thật |
| DELETE | `/{id}` | 204, sau khi có adapter khóa kỳ thật |

`contractId`, `from`, `to` là bắt buộc khi lọc/tính tổng; ngày lấy cả hai đầu mút. Không có dữ liệu trả `[]`. Danh sách sắp xếp theo ngày/ID. Tổng nhóm theo ID dịch vụ và đơn vị, không cộng container với tấn/chuyến/ngày lưu kho.

POST/PUT dùng cùng body, PUT thay toàn bộ các trường nhập:

```json
{
  "contractId": "<UUID hợp đồng>",
  "serviceCatalogItemId": "<UUID dịch vụ từ TASK-68>",
  "unitOfMeasureId": "<UUID đơn vị từ TASK-68>",
  "occurredOn": "2026-12-18",
  "quantity": 12.5,
  "note": "Sản lượng thực tế"
}
```

DTO kết quả gồm `id`, các ID trên, `serviceCode`, `unit` (mã đơn vị chuẩn, ví dụ `CONTAINER`), `occurredOn`, `quantity`, `note`. Mã dịch vụ/đơn vị, khách hàng và thông tin người tạo/cập nhật lấy từ server. Tổng trả `serviceCatalogItemId`, `serviceCode`, `unitOfMeasureId`, `unit`, `quantity`.

Điều kiện tạo/cập nhật:

- Số lượng từ 0 đến `99999999999999.9999`, không quá 4 chữ số thập phân; không âm và không âm thầm làm tròn. Ghi chú tối đa 1000 ký tự.
- Hợp đồng tồn tại, trạng thái **Active**, ngày hiện tại theo `Asia/Ho_Chi_Minh` trong thời hạn hợp đồng. Dùng `TimeProvider` để giả lập ngày trong test. Không tự chuyển Approved thành Active.
- Ngày phát sinh nằm trong thời hạn hợp đồng, gồm hai đầu mút.
- Dịch vụ, đơn vị tồn tại và cặp dịch vụ/đơn vị có trong bảng giá của chính hợp đồng.
- Kiểm tra kỳ nguồn lẫn kỳ đích khi sửa ngày hoặc đổi hợp đồng. Xóa kiểm tra kỳ của bản ghi hiện tại. Thêm vào kỳ đóng cũng bị chặn để tương thích yêu cầu TASK-82.

Mã lỗi: **400** dữ liệu/ngày/đơn vị không hợp lệ, **401** chưa đăng nhập, **403** sai phòng/quyền hoặc người dùng bị khóa, **404** không có tài nguyên tham chiếu/bản ghi, **409** hợp đồng chưa hiệu lực, kỳ đóng, thiếu phụ thuộc khóa kỳ hoặc xung đột cập nhật.

## Điểm tích hợp dành cho TASK-81/82

`IProductionPeriodGuard.AcquireWritableAsync(locations, ct)` nhận danh sách `(ContractId, OccurredOn)` và trả lease `IAsyncDisposable`. Service giữ lease đến sau `SaveChangesAsync`.

Khi TASK-81/82 cung cấp schema và nghiệp vụ chốt kỳ, cần đăng ký implementation thật thay `UnavailableProductionPeriodGuard`. Adapter phải tìm kỳ theo hợp đồng và khoảng ngày bao gồm hai đầu mút; trả 409 nếu kỳ đóng; phối hợp khóa/transaction với thao tác chốt kỳ và giữ khóa đến khi lease được giải phóng. Cần xử lý vị trí nguồn/đích theo thứ tự khóa ổn định để tránh deadlock. Không chỉ kiểm tra bool rồi nhả khóa trước khi ghi. Quy ước cho ngày chưa có kỳ cần được chốt cùng TASK-82.

Đây là hợp đồng tích hợp, chưa có adapter thật hoặc cơ chế chốt/mở khóa trong TASK-78. Cần bổ sung test cạnh tranh ghi/chốt kỳ trên PostgreSQL khi tích hợp TASK-82. Không sử dụng adapter trong test để mở ghi ở runtime.

## Kiểm thử đã thực hiện

Môi trường: .NET SDK 10.0.300, PostgreSQL 18.6 cục bộ; Docker daemon không chạy.

| Kiểm tra | Kết quả |
| --- | --- |
| Build toàn solution sau restore | Thành công, 0 lỗi; 4 cảnh báo NU1903 cho dependency `Microsoft.Bcl.Cryptography` 10.0.2 hiện có |
| Unit test TASK-78 | 20/20 pass |
| Toàn bộ unit test | 350/350 pass |
| HTTP/PostgreSQL TASK-78 | 2/2 pass; database ngẫu nhiên riêng đã xóa sau test |
| `PricingSchemaAndSeedTests` của TASK-68 | 4/4 pass |
| `git diff --check` | Pass |
| Test cũ `DataSeederTests` chạy thêm | Fail `42P01: relation public.units_of_measure does not exist`: test trỏ thẳng `qtkd_db` chưa áp dụng schema TASK-68, không tự migrate hoặc sửa test ngoài phạm vi |

PostgreSQL test xác minh migration từ database mới, không pending migration/model, seed chạy lại, 401/403, lỗi thiếu phụ thuộc 409, Swagger hoạt động, CRUD/tổng qua HTTP với adapter test, chặn ghi/sửa/xóa kỳ đóng, CHECK số lượng và FK dịch vụ. Unit test phủ thêm các biên ngày, số 0, số âm/độ chính xác, hợp đồng chưa Active/hết hạn/chưa đến hạn, dịch vụ sai hợp đồng hoặc đơn vị, sai quyền và sửa từ/đến vị trí khóa. Chưa chạy toàn bộ integration suite hoặc testcontainers do Docker không sẵn sàng. Chưa test khóa kỳ thật, chưa test cạnh tranh chốt kỳ; phụ thuộc TASK-81/82.

Chạy lại:

```powershell
dotnet test tests/UnitTests/Qtkd.UnitTests.csproj --no-restore -m:1
dotnet test tests/IntegrationTests/Qtkd.IntegrationTests.csproj --no-restore -m:1 --filter FullyQualifiedName~PricingSchemaAndSeedTests
$env:TASK78_POSTGRES_CONNECTION = '<PostgreSQL connection có quyền CREATE DATABASE>'
dotnet test tests/IntegrationTests/Qtkd.IntegrationTests.csproj --no-restore -m:1 --filter FullyQualifiedName~ProductionTask78PostgresTests
Remove-Item Env:TASK78_POSTGRES_CONNECTION
```

Fixture PostgreSQL tự tạo database `qtkd_task78_test_<UUID>` và chỉ xóa database đó. Nếu thiếu biến môi trường, hai test PostgreSQL được skip. Không đưa thông tin đăng nhập thực tế vào tài liệu.

## File thay đổi

- `src/Modules/Production/Controllers/ProductionRecordsController.cs`: endpoint và JWT.
- `src/Modules/Production/DTOs/ProductionDtos.cs`: request/response.
- `src/Modules/Production/Services/ProductionService.cs`: CRUD, kiểm tra và tổng.
- `src/Modules/Production/Services/IProductionPeriodGuard.cs`: boundary khóa kỳ và lỗi phụ thuộc.
- `src/Modules/Production/Entities/ProductionEntities.cs`: bổ sung ngày/ID dịch vụ, đơn vị; tách scaffold kỳ cũ.
- `src/Modules/Production/Persistence/Configurations/ProductionRecordConfiguration.cs`: mapping và CHECK.
- `src/Modules/Production/Persistence/ProductionDbContext.cs`: mapping dùng chung schema public.
- `src/Modules/Production/Extensions/ProductionModuleExtensions.cs`: DI.
- `src/Modules/Production/Qtkd.Modules.Production.csproj`: tham chiếu các module tái sử dụng.
- `src/Api/Persistence/QtkdDbContext.cs`: đưa bản ghi và các FK vào migration thống nhất.
- `src/Api/Persistence/QtkdDataSeeder.cs`: quyền production.manage.
- `src/Api/Migrations/20261218090217_AddProductionRecordsTask78.cs` và `.Designer.cs`: migration mới.
- `src/Api/Migrations/QtkdDbContextModelSnapshot.cs`: snapshot.
- `tests/UnitTests/ProductionTask78Tests.cs` và `tests/UnitTests/Qtkd.UnitTests.csproj`: unit test và tham chiếu.
- `tests/IntegrationTests/ProductionTask78PostgresTests.cs`: test PostgreSQL/HTTP độc lập.
- `docs/sprint-3/task78-production-api-guide.md`: tài liệu này.

Excel là file untracked có sẵn trước khi làm, không được chỉnh sửa. Không commit, push, merge hoặc chuyển nhánh.
