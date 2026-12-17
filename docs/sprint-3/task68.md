# TASK-68 — Bảng giá và danh mục dịch vụ

**Sprint:** 03
**Product Backlog:** PB-20
**Ngày cập nhật:** 17/12/2026
**Trạng thái triển khai:** Đã triển khai phần entity, schema và seed trong workspace; migration chưa được merge.

## Phạm vi

TASK-68 bổ sung dữ liệu nền cho bảng giá logistics: nhóm dịch vụ, đơn vị tính, danh mục dịch vụ, bảng giá và các dòng đơn giá. Mỗi bảng giá phải gắn với một hợp đồng cụ thể.

## Những phần đã thực hiện

### Entity và cấu hình EF Core

- `ServiceCategory`: nhóm dịch vụ như bốc xếp, vận chuyển, kho bãi, hải quan và logistics tích hợp.
- `UnitOfMeasure`: các đơn vị container, tấn, chuyến, ngày lưu kho và bộ chứng từ.
- `ServiceCatalogItem`: dịch vụ chuẩn, liên kết tới nhóm dịch vụ và đơn vị tính, có đơn giá mặc định.
- `PriceList`: bảng giá có thời hạn hiệu lực, phiên bản, trạng thái, cờ `IsUsed` và liên kết bắt buộc tới hợp đồng (`ContractId`).
- `PriceItem`: dòng giá liên kết bảng giá, dịch vụ và đơn vị tính.
- Các cấu hình EF Core tạo bảng `service_categories`, `units_of_measure`, `service_catalog_items`, `price_lists` và `price_items`, kèm khóa ngoại, chỉ mục và ràng buộc dữ liệu.

### Ràng buộc dữ liệu

- Ngày bắt đầu không lớn hơn ngày kết thúc (`ck_price_lists_valid_dates`, PRC-02).
- Đơn giá không âm (`ck_price_items_unit_price`); đơn giá mặc định trong danh mục dịch vụ cũng không âm.
- `ContractId` của bảng giá là bắt buộc và tham chiếu tới hợp đồng.
- Phiên bản bảng giá phải từ 1 trở lên; số lượng tối thiểu không âm; VAT nằm trong khoảng 0–1.
- Mã dịch vụ trong cùng một bảng giá là duy nhất.

### Migration

- Đã tạo migration `20261217101623_AddPricingAndServiceCatalogTables` cùng file designer và cập nhật `QtkdDbContextModelSnapshot`.
- Migration tạo năm bảng giá/danh mục và các khóa ngoại tới hợp đồng, khách hàng, nhóm dịch vụ, đơn vị tính và bảng giá phiên bản trước.
- Migration hiện vẫn là file mới trong working tree; chưa được merge vào nhánh chung.

### Seed dữ liệu

- Seed tự động theo cơ chế khởi động hiện có của API trong môi trường Development, có tính idempotent.
- Seed 5 đơn vị tính, 5 nhóm dịch vụ và 7 dịch vụ logistics mẫu, bao gồm bốc xếp container, vận chuyển container/hàng rời, lưu kho theo ngày và dịch vụ hải quan.
- Bảng giá mẫu `BG-2026-0001` gồm hai dòng giá bốc xếp container. Bảng giá mẫu được tạo khi hệ thống đã có hợp đồng và sẽ liên kết với hợp đồng đó; nếu chưa có hợp đồng, danh mục vẫn được seed và bảng giá mẫu được bổ sung ở lần seed sau khi hợp đồng tồn tại.

## Kiểm tra

- Đã bổ sung `PricingSchemaAndSeedTests` để kiểm tra mapping, các ràng buộc, khóa ngoại, liên kết hợp đồng và tính idempotent của seed.
- `git diff --check` không phát hiện lỗi khoảng trắng.
- Build API chưa xác nhận được trong môi trường hiện tại: `dotnet build` thoát mã 1 nhưng không đưa ra cảnh báo hay lỗi biên dịch (0 warnings, 0 errors). Các kiểm tra tự động trong file test chưa được chạy.

## File liên quan

- `src/Modules/Pricing/Entities/PricingEntities.cs`
- `src/Modules/Pricing/Persistence/Configurations/`
- `src/Modules/Pricing/Persistence/PricingDbContext.cs`
- `src/Api/Persistence/QtkdDbContext.cs`
- `src/Api/Persistence/QtkdDataSeeder.cs`
- `src/Api/Migrations/20261217101623_AddPricingAndServiceCatalogTables.cs`
- `tests/IntegrationTests/PricingSchemaAndSeedTests.cs`
