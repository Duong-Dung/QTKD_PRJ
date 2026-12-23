# TASK-88 — Bộ tính bảng thanh toán (`PaymentCalculator`)

## 1. Mục tiêu & phạm vi
Triển khai bộ tính bảng thanh toán (`PaymentCalculator`) và nối vào API tạo bảng thanh toán (`POST /api/v1/payments`) để tự động tổng hợp sản lượng thuộc kỳ đã chốt theo đơn giá hiệu lực tại ngày phát sinh, đáp ứng các quy tắc **PAY-01**, **PAY-02**, **PAY-03**, **PAY-04** và **PRC-05**.

---

## 2. Các quy tắc nghiệp vụ đã cài đặt

### 2.1. Điều kiện lập bảng thanh toán
- **Phân quyền Kế toán phụ trách:** chỉ người dùng được gán làm Kế toán phụ trách hợp đồng (`Contract.PaymentOwnerUserId`) mới được tạo bảng thanh toán (`409` nếu hợp đồng chưa gán kế toán phụ trách; `403` nếu khác người phụ trách).
- **PAY-01 (Hợp đồng & bảng giá hiệu lực):**
  - Hợp đồng phải ở trạng thái đã duyệt / đang hiệu lực (`Approved`/`Active`) và khoảng kỳ thanh toán phải giao với hiệu lực hợp đồng (`EffectiveFrom`..`EffectiveTo`).
  - Hợp đồng phải có ít nhất một bảng giá `Effective` giao với khoảng thời gian của kỳ.
- **PAY-02 (Kỳ đã chốt & sản lượng thuộc kỳ):**
  - Kỳ thanh toán phải đang ở trạng thái đã chốt (`Closed` / `IsClosed = true`).
  - Chỉ lấy các bản ghi sản lượng của hợp đồng có `OccurredOn` nằm trong `[FromDate, ToDate]` của kỳ đã chốt.
- **Chống trùng bảng đang hoạt động:** Nếu cặp `(ContractId, PeriodId)` đã có bảng thanh toán khác `Cancelled`, trả về `409 Conflict` kèm mã (`StatementNumber`) và trạng thái hiện tại.

### 2.2. Công thức tính (`PaymentCalculator`)
1. Với mỗi bản ghi sản lượng trong kỳ, tìm dòng đơn giá đang `Effective` tại ngày phát sinh (`ValidFrom <= OccurredOn <= ValidTo`) khớp theo `ServiceCatalogItemId` hoặc `ServiceCode`. Nếu không có đơn giá hiệu lực tại ngày phát sinh → trả `409 Conflict`.
2. Gom nhóm theo `(ServiceCode, UnitPrice)` để cộng dồn sản lượng (`Quantity`); khi đơn giá thay đổi giữa kỳ sẽ tự động tách thành các dòng riêng theo từng mức giá.
3. **Làm tròn:**
   - Thành tiền từng dòng: `Amount = RoundToTenDong(UnitPrice * Quantity)` (làm tròn đến `10` đồng, `MidpointRounding.AwayFromZero`).
   - Tiền hàng: `TotalAmount = Sum(Amount)`.
   - Thuế VAT `10%`: `VatAmount = RoundToTenDong(TotalAmount * 0.10m)`.
   - Tổng thanh toán: `GrandTotal = TotalAmount + VatAmount`.
4. **PAY-04:** Chặn (`400 ValidationAppException`) nếu số lượng, đơn giá, tiền hàng, thuế hoặc tổng tiền bị âm, hoặc thiếu dịch vụ bắt buộc (`ServiceCatalogItem.IsRequiredForBilling = true`).
5. **PAY-03 & PRC-05:** Lưu snapshot (`ServiceCode`, `ServiceName`, `Unit`, `UnitPrice`, `Quantity`, `Amount`, `VatRate`, `VatAmount`, `LineTotal`) vào `payment_lines` và đánh dấu `IsUsed = true` trên các bảng giá đã tham gia tính tiền.

### 2.3. API xem trước kết quả

`POST /api/v1/payments/preview` nhận `contractId` và `periodId`, áp dụng cùng kiểm tra Kế toán phụ trách, hợp đồng, kỳ đã chốt, bảng trùng và bộ tính với luồng tạo bảng. Trả các dòng snapshot dự kiến cùng tiền hàng, VAT và tổng; không tạo bảng thanh toán, không đánh dấu bảng giá đã sử dụng. Chỉ tài khoản Kế toán phụ trách được gọi.

---

## 3. Các tệp đã thêm / cập nhật

| Thành phần | Tệp | Mô tả |
|---|---|---|
| Contract liên module | `src/BuildingBlocks/Contracts/ModuleContracts.cs` | Thêm `PaymentOwnerUserId` vào `ContractLookupDto`; thêm `IProductionRecordLookupService`, `IPricingBillingLookupService` và `MarkPriceListsUsedAsync` trên `IPricingUsageTracker`. |
| Module Contracts | `src/Modules/Contracts/Services/ContractLookupService.cs` | Trả thêm `PaymentOwnerUserId` khi tra cứu hợp đồng. |
| Module Production | `src/Modules/Production/Services/ProductionRecordLookupService.cs`<br>`src/Modules/Production/Extensions/ProductionModuleExtensions.cs` | Triển khai & đăng ký `IProductionRecordLookupService` lấy sản lượng theo `(ContractId, FromDate, ToDate)`. |
| Module Pricing | `src/Modules/Pricing/Services/PricingBillingLookupService.cs`<br>`src/Modules/Pricing/Services/PricingService.cs`<br>`src/Modules/Pricing/Extensions/PricingModuleExtensions.cs` | Triển khai & đăng ký `IPricingBillingLookupService` lấy đơn giá `Effective` và dịch vụ bắt buộc; thêm `MarkPriceListsUsedAsync`. |
| Module Payments | `src/Modules/Payments/Services/PaymentCalculator.cs`<br>`src/Modules/Payments/Services/PaymentStatementService.cs`<br>`src/Modules/Payments/Controllers/PaymentsController.cs`<br>`src/Modules/Payments/DTOs/PaymentDtos.cs`<br>`src/Modules/Payments/Extensions/PaymentsModuleExtensions.cs` | Cài đặt `PaymentCalculator`, API xem trước không ghi dữ liệu, nối vào luồng tạo và truyền `actorUserId` từ JWT. |
| Unit Tests | `tests/UnitTests/PaymentCalculatorUnitTests.cs` | Kiểm thử 3 kịch bản số, quyền kế toán phụ trách, tính xem trước không lưu dữ liệu, trùng `409`, `PAY-04` và `IsUsed`. |

---

## 4. Kiểm thử
Lệnh kiểm tra:
```powershell
dotnet test tests/UnitTests/Qtkd.UnitTests.csproj --no-restore --filter "FullyQualifiedName~PaymentCalculatorUnitTests|FullyQualifiedName~PaymentStatementCancellationUnitTests|FullyQualifiedName~PaymentSchemaUnitTests"
```
Trước khi bổ sung API xem trước, lần chạy được ghi nhận là **7/7 PASS**. Thay đổi này thêm kiểm tra unit cho preview; chưa chạy lại nhóm kiểm thử trong môi trường hiện tại vì không có .NET SDK.
