# TASK-91 — Đối soát và gửi duyệt bảng thanh toán

Nguồn yêu cầu là `Nhom3_SprintPlan (2).xlsx`, sheet **Sprint Backlog**, dòng 95 (PB-27, Huy). TASK-87 quản lý dữ liệu bảng thanh toán, TASK-88 lập bảng và tính tiền. TASK-91 bắt đầu từ bảng đã tính xong.

**Trạng thái trên Huy.** Đã có API, kiểm tra quyền, quy tắc chuyển trạng thái, seed và kết nối Workflow Engine theo TASK-75. Model `PaymentStatement` hiện có chưa chứa người đối soát, thời điểm và ghi chú. Chưa có migration tương ứng trong `QtkdDbContext`. Khi cần truy cập dữ liệu, `UnavailablePaymentWorkflowStore` trả 409 và dừng trước khi tạo workflow. Không có dữ liệu giả trong ứng dụng. Cần nối adapter thật sau merge để nghiệm thu toàn chuỗi.

## API

Cả hai lệnh dùng JWT Bearer và JSON. Server lấy ID người dùng từ NameIdentifier hoặc sub, tra lại tài khoản, phòng đang hoạt động và quyền trong Identity. ADMIN cũng phải đúng phòng.

### POST /api/v1/payments/{id}/reconcile

Phòng Khai thác (`KT`) cần `payment.reconcile`. Seed cấp quyền này cho STAFF, MANAGER và ADMIN theo cơ chế cấp toàn quyền hiện có. Điều kiện phòng vẫn áp dụng cho từng lần gọi.

```json
{ "customerConfirmationNote": "Khách hàng xác nhận đủ sản lượng kỳ tháng 11." }
```

Ghi chú sau khi bỏ khoảng trắng hai đầu phải có từ 1 đến 1.000 ký tự. Giới hạn 1.000 là lựa chọn triển khai, cần đối chiếu độ dài cột thật. Chỉ cho phép `Calculated → Reconciled`. HTTP 200 trả `id`, `status`, `reconciledBy`, `reconciledAt`, `customerConfirmationNote`. Người và giờ UTC do server xác định. Gọi lại không ghi đè xác nhận.

### POST /api/v1/payments/{id}/submit

TASK-93 mô tả Kế toán gửi duyệt. TASK-91 không chỉ định quyền gửi riêng nên dùng phòng `TCKT` và quyền sẵn có `payment.manage`. Quy tắc người phụ trách **lập** bảng thuộc TASK-88. Nhóm trưởng cần kiểm tra quyền thực tế của nhân viên Kế toán vì seed hiện chưa cấp `payment.manage` cho STAFF.

```json
{ "comment": "Đã hoàn tất đối soát" }
```

Có thể gửi `{}`. Comment tối đa 1.000 ký tự. Header tùy chọn `Idempotency-Key` theo quy tắc Workflow Engine. Dùng lại cùng khóa khi thử lại cùng yêu cầu. HTTP 200 trả `workflowInstanceId`, `currentStepOrder`, `currentAssigneeUserId`, `status` và `isIdempotentReplay`. Status ở đây là trạng thái workflow khi gửi. Phát lại kết quả cũ không đưa bảng đã duyệt về Submitted.

| Tình huống | Kết quả |
| --- | --- |
| Sai dữ liệu, ID rỗng | 400 |
| Thiếu JWT hoặc sai quyền/phòng | 401 hoặc 403 |
| Adapter thật không tìm thấy bảng | 404 |
| Chưa nối adapter, xung đột phiên bản, sửa sau gửi hoặc đối soát lại | 409 |
| Draft, Calculated hoặc Reconciled thiếu bằng chứng khi gửi | 422 với thông báo `cần Khai thác đối soát với khách hàng trước` |

## Quy trình và PAY-05

- Seed `PAYMENT_STATEMENT_APPROVAL` v1 theo loại `PaymentStatement`, bước 1 MANAGER/TCKT, bước 2 DIRECTOR/BGD. Giữ nguyên quy trình đang hoạt động hoặc seed v1 đã tắt. Kiểm tra cấu hình đang dùng khi triển khai trên database cũ.
- Gửi thành công chuyển Reconciled sang Submitted. Bước đầu duyệt xong bảng vẫn Submitted. Chỉ người được giao bước hiện tại mới được quyết định. Seed mẫu chỉ có một quản lý TCKT nên người gửi có thể đồng thời được giao bước đầu. Excel không quy định tách hai người.
- Dùng `GET /api/v1/workflow/inbox` và `POST /api/v1/workflow/{instanceId}/approve`, `reject` hoặc `request-revision` với `stepInstanceId` và `comment`. Từ chối và yêu cầu sửa cần lý do. Engine lưu lịch sử và gọi `PaymentWorkflowSubject` để đồng bộ Approved, Rejected hoặc RevisionRequested từ Submitted. Xem `GET /api/v1/workflow/PaymentStatement/{id}/timeline`.
- `PaymentEditGuard.EnsureEditable` chỉ cho qua Draft, Calculated, Reconciled. Hai API trên áp dụng thêm điều kiện riêng. Guard không tự chặn các lệnh ghi ở module khác. Hồ sơ điều chỉnh và hủy bảng nằm ngoài TASK-91.

## Việc nhóm trưởng cần làm sau merge

1. Đối chiếu TASK-87/88 với `src/Modules/Payments/Reconciliation/IPaymentWorkflowStore.cs`. Dùng đúng entity, khóa và migration đã merge. Ánh xạ ID, trạng thái, xmin/RowVersion và ba trường xác nhận vào `PaymentWorkflowState`. Khi thiếu một trường, trả Confirmation rỗng. Không suy ra xác nhận từ UpdatedBy hay comment workflow.
2. Thay đăng ký `UnavailablePaymentWorkflowStore` trong `PaymentsModuleExtensions` bằng adapter scoped. `FindAsync` trả null khi không có bảng. `SaveAsync` kiểm tra trạng thái và phiên bản ban đầu, ghi người cập nhật, trạng thái và bằng chứng. Giữ nguyên bằng chứng khi trình và duyệt, bảo toàn số tiền và từng dòng. Khi mất cạnh tranh ném `DbUpdateConcurrencyException`.
3. Dùng chính `PaymentsDbContext` scoped đã tham gia transaction của `WorkflowDecisionUnitOfWork`. Nếu TASK-88 dùng context khác, nối context đó vào cùng connection và transaction trước khi ghi. Không commit riêng. Kiểm thử rollback sau khi ghi thật ở cả submit và quyết định cuối.
4. Gọi guard trên trạng thái đọc từ DB trước mọi sửa bảng, dòng hoặc tính lại của TASK-88. Kiểm tra phiên bản bảng cha ngay trong giao dịch, kể cả khi chỉ sửa dòng. Nếu sửa nội dung đã đối soát, cần vô hiệu hóa xác nhận cũ và yêu cầu đối soát lại trước khi gửi. Đối chiếu quyền TCKT, mã endpoint và dữ liệu hiển thị inbox với nhóm phụ trách.
5. Chạy lại trên DB tạm đã migrate bằng bảng thật do TASK-88 tạo. Kiểm tra hai yêu cầu đồng thời, thiếu quyền, thiếu xác nhận, hai bước duyệt, cấm sửa sau gửi và sau duyệt. Không dùng adapter kiểm thử trong production.

## Kiểm thử

```powershell
dotnet build QtkdSolution.sln --no-restore -m:1
dotnet test tests/UnitTests --no-build --no-restore
# Đặt TASK43_POSTGRES_CONNECTION tới PostgreSQL thử nghiệm có quyền tạo DB tạm.
dotnet test tests/IntegrationTests --no-build --no-restore --filter "FullyQualifiedName~PaymentReconciliationTask91"
```

Build đạt với 7 cảnh báo NU1903 liên quan Microsoft.Bcl.Cryptography 10.0.2. Unit đạt 441/441, gồm 16 ca TASK-91. Tích hợp TASK-91 đạt 4/4 trên PostgreSQL tạm. HTTP, Identity, workflow, seed, phân công, phát lại và rollback workflow dùng code thật. Chỉ phần lưu bảng dùng adapter trong bộ test, có kiểm tra hai context cùng transaction. Chưa xác minh lưu hay rollback dữ liệu thanh toán thật.

Nhóm hồi quy đã chọn gồm TASK-91, TASK-75, cấu hình API/PostgreSQL, gửi, duyệt và inbox PostgreSQL đạt 88/89. Hai fixture cấu hình tắt seed PaymentStatement trước khi tạo quy trình riêng trong DB test. Ca `WorkflowDecisionPostgresTests.MigrationUpgradesExistingPendingData_AndPermitsCancelledWithoutLosingRows` còn lỗi PostgreSQL 42P01 vì gọi SeedPricingCatalogAsync khi migration lịch sử chưa có `public.units_of_measure`. Không thay đổi migration hoặc ca kiểm thử đó.
