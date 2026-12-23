# TASK-70, TASK-77, TASK-80, TASK-89 — Giao diện bảng giá, sản lượng và thanh toán

## 1. Phạm vi

Tài liệu ghi lại phần giao diện Sprint 3 được hoàn thiện cho bốn task:

- **TASK-70:** Tab bảng giá trong chi tiết hợp đồng.
- **TASK-77:** Gửi duyệt bảng giá và duyệt qua workflow dùng chung.
- **TASK-80:** Nhập sản lượng cho Khai thác.
- **TASK-89:** Tab thanh toán trong chi tiết hợp đồng, gồm xem trước cách tính.

Các màn hình dùng API và component hiện có khi có thể. Riêng chức năng xem trước bảng thanh toán cần một endpoint mới ở Payments vì trước thay đổi này API chỉ có thao tác tạo bảng, không có API tính thử không lưu dữ liệu.

## 2. TASK-70 — Tab bảng giá

`ContractPricingTab` được dùng trong tab **Bảng giá** ở chi tiết hợp đồng. Tab tải danh sách bảng giá và danh mục dịch vụ, hiển thị mã, phiên bản, trạng thái, khoảng hiệu lực và các dòng dịch vụ.

Form tạo, sửa và tạo phiên bản cho phép nhập tên/nhóm, ngày hiệu lực, thêm hoặc xóa dòng, chọn dịch vụ, đơn vị và đơn giá. Lỗi API được hiển thị ngay trong form; các lỗi validation có danh sách chi tiết từ `ProblemDetails.errors`. Bảng giá đã sử dụng được khóa sửa theo quy tắc hiện hành và yêu cầu tạo phiên bản mới.

API chính:

| Thao tác | API |
| --- | --- |
| Lấy danh mục | `GET /api/v1/pricing/catalog` |
| Lấy bảng giá theo hợp đồng | `GET /api/v1/pricing?contractId={id}` |
| Tạo bảng giá | `POST /api/v1/pricing` |
| Cập nhật bảng giá | `PUT /api/v1/pricing/{id}` |
| Tạo phiên bản | `POST /api/v1/pricing/{id}/versions` |

## 3. TASK-77 — Gửi duyệt và duyệt bảng giá

Nút **Gửi duyệt** gọi workflow submit cho PriceList, gửi `Idempotency-Key` mới và tải lại trạng thái từ API. Giao diện không còn dùng nút phê duyệt trực tiếp của Pricing; việc duyệt/từ chối thực hiện qua engine workflow chung.

Tiến độ trên từng bảng giá dùng `WorkflowApprovalStepper`. Khi có bước đang xử lý, người dùng có thể mở trang duyệt PriceList. `WorkflowReviewPage` tải nội dung và các dòng giá, đồng thời dùng cùng cơ chế quyết định của trang duyệt hợp đồng: duyệt, yêu cầu chỉnh sửa hoặc từ chối. Từ chối/yêu cầu chỉnh sửa bắt buộc nhập lý do. Lỗi `403` và `409` được thông báo trên giao diện; lý do đã ghi được hiển thị với bảng giá bị từ chối.

API chính:

| Thao tác | API |
| --- | --- |
| Gửi duyệt | `POST /api/v1/pricing/price-lists/{id}/submit` |
| Tiến độ | `GET /api/v1/workflow/PriceList/{id}/timeline` |
| Hộp thư duyệt | `GET /api/v1/workflow/inbox` |
| Quyết định | `POST /api/v1/workflow/{workflowInstanceId}/approve`, `/reject` hoặc `/request-revision` |

Quy trình và điều kiện nghiệp vụ phía backend được mô tả trong [task75-pricelist-workflow-guide.md](./task75-pricelist-workflow-guide.md).

## 4. TASK-80 — Màn hình nhập sản lượng

Không gian **Khai thác** (`/production`) cho phép chọn hợp đồng, lọc ngày và xem các bản ghi sản lượng theo ngày/dịch vụ. Có thể thêm, sửa hoặc xóa bản ghi với đơn vị mặc định của dịch vụ; bảng tổng hợp hiển thị tổng lượng theo dịch vụ và đơn vị.

Mỗi bản ghi được đối chiếu với kỳ của hợp đồng. Dòng trong kỳ `Closed`/`IsLocked` bị khóa sửa và xóa. Nếu không tải được trạng thái kỳ, giao diện khóa thao tác ghi thay vì giả định kỳ đang mở. Thao tác vẫn được backend kiểm tra lại.

Khu vực CSV cho phép tải mẫu và nhập file. Khi API trả lỗi theo dòng, giao diện trình bày danh sách lỗi kèm số dòng; nếu nhập thành công, màn hình tải lại sản lượng và tổng.

API chính:

| Thao tác | API |
| --- | --- |
| Danh sách sản lượng | `GET /api/v1/production/records?contractId={id}&from={date}&to={date}` |
| Tổng theo dịch vụ/đơn vị | `GET /api/v1/production/records/totals?contractId={id}&from={date}&to={date}` |
| Thêm/cập nhật/xóa | `POST /api/v1/production/records`, `PUT /api/v1/production/records/{id}`, `DELETE /api/v1/production/records/{id}` |
| Tải CSV mẫu / nhập CSV | `GET /api/v1/production/records/csv-template`, `POST /api/v1/production/records/import-csv` |
| Đọc kỳ theo hợp đồng | `GET /api/v1/production/periods?contractId={id}` |

Quy tắc API sản lượng và giới hạn phụ thuộc kỳ được mô tả trong [task78-production-api-guide.md](./task78-production-api-guide.md) và [task82-production-period-api-guide.md](./task82-production-period-api-guide.md).

## 5. TASK-89 — Tab thanh toán và xem trước

Tab **Thanh toán** trong chi tiết hợp đồng hiển thị mã bảng, kỳ, tổng tiền, trạng thái và Kế toán phụ trách. Kế toán phụ trách hiện được xác định từ `paymentOwnerUserId`; nếu người xem là người được gán, giao diện hiển thị tên tài khoản hiện tại, nếu không thì hiển thị mã tài khoản.

Nút **Tạo bảng thanh toán** chỉ bật khi người dùng hiện tại khớp với Kế toán phụ trách. Người khác thấy lý do bị khóa. Form chỉ cho chọn kỳ đã chốt; kỳ đã có bảng thanh toán chưa hủy được đánh dấu và có liên kết mở bảng hiện hữu.

Trước khi tạo, Kế toán phụ trách yêu cầu xem trước. Kết quả hiển thị các dòng dịch vụ với đơn giá và sản lượng dự kiến, tiền hàng, VAT 10% và tổng thanh toán. Khi xác nhận tạo, API tạo bảng vẫn tự tính lại từ dữ liệu backend; preview không được dùng làm dữ liệu đầu vào để ghi bảng.

Chi tiết bảng thanh toán tiếp tục hiển thị snapshot đã lưu: đơn giá lúc tính, sản lượng, thành tiền từng dòng, tiền hàng, VAT và tổng.

### API preview mới

```text
POST /api/v1/payments/preview
```

Request dùng `contractId` và `periodId`, cùng định dạng chọn kỳ khi tạo bảng. Endpoint kiểm tra người gọi có phải Kế toán phụ trách, hợp đồng hợp lệ, kỳ thuộc hợp đồng và đã chốt, bảng thanh toán chưa tồn tại, sau đó chạy cùng `PaymentCalculator` với luồng tạo. Trả các dòng và tổng dự kiến. Endpoint không tạo `PaymentStatement`, không lưu dòng thanh toán và không đánh dấu bảng giá đã sử dụng. API tạo thật vẫn là `POST /api/v1/payments`.

Các quy tắc tính và API gốc được mô tả trong [task88-payment-calculator-guide.md](./task88-payment-calculator-guide.md).

## 6. Tệp liên quan

- `src/Web/src/components/ContractPricingTab.tsx`
- `src/Web/src/components/ContractPaymentsTab.tsx`
- `src/Web/src/components/ProductionRecordsTab.tsx`
- `src/Web/src/pages/Sprint3ModuleWorkspacePage.tsx`
- `src/Web/src/pages/WorkflowReviewPage.tsx`
- `src/Web/src/services/pricingService.ts`
- `src/Web/src/services/productionService.ts`
- `src/Web/src/services/paymentService.ts`
- `src/Modules/Payments/Controllers/PaymentsController.cs`
- `src/Modules/Payments/Services/PaymentStatementService.cs`
- `tests/UnitTests/PaymentCalculatorUnitTests.cs`
- `src/Web/src/components/Sprint3Tabs.test.tsx`

## 7. Kiểm tra

- `npm.cmd run build` trong `src/Web`: **thành công** (TypeScript và Vite build). Vite báo cảnh báo kích thước bundle trên 500 kB.
- `git diff --check`: **thành công**.
- Test UI `Sprint3Tabs.test.tsx`: **chưa chạy được**, môi trường hiện tại không có Vitest (`vitest` không được nhận diện).
- Unit test `PaymentCalculatorUnitTests`: **chưa chạy được**, môi trường hiện tại không có .NET CLI (`dotnet` không được nhận diện).

Các test UI cho stepper PriceList, khóa dòng sản lượng kỳ đã chốt và preview thanh toán đã được bổ sung; unit test thanh toán có kiểm tra preview không ghi dữ liệu. Kết quả của các test này chưa được xác nhận do thiếu test runner/runtime.
