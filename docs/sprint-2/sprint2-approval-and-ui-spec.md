# TÀI LIỆU THỐNG NHẤT QUY TRÌNH PHÊ DUYỆT & ĐẶC TẢ ĐIỀU CHỈNH GIAO DIỆN (SPRINT 02)

> **Dự án:** Hệ thống Quản trị Kinh doanh (QTKD ABC Logistics)  
> **Phạm vi tác động:** TASK-40 đến TASK-46, TASK-53, TASK-67 | Các phân hệ: Workflow, Contracts, Customers, Pricing, Payments & Frontend Web  
> **Phiên bản:** 1.0 · **Ngày lập:** 30/11/2026 · **Trạng thái:** Đã thống nhất & Chốt phương án triển khai  

---

## 📑 MỤC LỤC
1. [Thống nhất 6 Điểm về Người duyệt trong Quy trình Phê duyệt (APR-01 .. APR-04)](#1-thống-nhất-6-điểm-về-người-duyệt-trong-quy-trình-phê-duyệt)
2. [Quy tắc Sinh mã Tự động: Mã Khách hàng & Mã Hợp đồng](#2-quy-tắc-sinh-mã-tự-động-mã-khách-hàng--mã-hợp-đồng)
3. [Điều chỉnh Giao diện Chi tiết Khách hàng (Customer Detail)](#3-điều-chỉnh-giao-diện-chi-tiết-khách-hàng-customer-detail)
4. [Đặc tả Nghiệp vụ & Giao diện Mục Phụ lục Hợp đồng (Contract Addenda)](#4-đặc-tả-nghiệp-vụ--giao-diện-mục-phụ-lục-hợp-đồng-contract-addenda)
5. [Báo cáo Rà soát Sai sót & Bất cập trên Giao diện Hiện tại (UI Audit Report)](#5-báo-cáo-rà-soát-sai-sót--bất-cập-trên-giao-diện-hiện-tại-ui-audit-report)
6. [Kế hoạch Phân công Triển khai Sprint 2](#6-kế-hoạch-phân-công-triển-khai-sprint-2)

---

## 🎯 1. Thống nhất 6 Điểm về Người duyệt trong Quy trình Phê duyệt

Nhóm đã chính thức thống nhất 6 quyết định kỹ thuật làm nền tảng cho việc cài đặt Workflow Engine và Giao diện Quản trị Quy trình:

```mermaid
flowchart TD
    Start([Nhân viên soạn hồ sơ HĐ / Biểu giá / Bảng thanh toán]) --> Submit[Bấm 'Gửi trình duyệt']
    Submit --> StepConfig{Cấu hình Bước duyệt}
    
    StepConfig -->|Chỉ định Người cụ thể| DirectUser[Gán thẳng cho User chỉ định]
    StepConfig -->|Chỉ định Vai trò + Phòng ban| FilterUsers[Lọc danh sách User thỏa mãn Role & Dept]
    
    FilterUsers --> WorkloadBalancing[Thuật toán Cân bằng tải: Chọn người có ít bước Pending nhất]
    WorkloadBalancing --> SingleAssignee[Chốt ĐÍCH DANH 1 Người duyệt cho bước hiện tại]
    DirectUser --> SingleAssignee
    
    SingleAssignee --> StepRunning[Hồ sơ hiển thị trong Inbox của Người được giao]
    StepRunning --> Decision{Người được giao xử lý}
    
    Decision -->|Nút 'Phê duyệt'| Approved[Chuyển bước tiếp theo / Hoàn tất hồ sơ]
    Decision -->|Nút 'Yêu cầu chỉnh sửa'| Revise[Trạng thái RevisionRequested: Mở khóa cho người gửi sửa]
    Decision -->|Nút 'Từ chối'| Reject[Trạng thái Rejected: Đóng hồ sơ, không thể gửi tiếp]
```

### Chi tiết 6 Điểm đã chốt:

| Điểm | Vấn đề thống nhất | Phương án đã chốt | Chi tiết cài đặt & Quy chuẩn kỹ thuật |
| :---: | :--- | :---: | :--- |
| **Điểm 1** | Cấu hình người duyệt ở từng bước | **1-C** *(Cho phép cả hai, mặc định là Vai trò + Phòng ban)* | • CSDL bảng `workflow_step_definitions` đã có `assignee_type` (`User` hoặc `RoleInDepartment`).<br>• Khi chọn `RoleInDepartment`, cấu hình lưu `assignee_role_id` và `assignee_department_id`.<br>• Khi chọn `User`, cấu hình lưu `assignee_user_id` cụ thể.<br>• Mặc định trên Form cấu hình ưu tiên chọn `RoleInDepartment` để linh hoạt nhân sự. |
| **Điểm 2** | Gán người xử lý khi nhân viên gửi duyệt | **2-A** *(Chốt thành MỘT người cụ thể ngay lúc gửi)* | • Đáp ứng chuẩn **APR-01**: Quyền duyệt được phân bổ đích danh, không chỉ kiểm tra vai trò chung chung.<br>• Khi tạo `workflow_step_instances`, trường `assignee_user_id` **bắt buộc có giá trị GUID của 1 người dùng duy nhất**.<br>• Chỉ người dùng này khi đăng nhập mới nhìn thấy nút duyệt trên giao diện. |
| **Điểm 3** | Chọn ai khi phòng ban có nhiều người cùng vai trò | **3-A** *(Chọn người đang có ít bước chờ xử lý nhất - Least Loaded)* | • Thuật toán truy vấn: `COUNT(wsi.id)` với `status = 'Pending'` gán cho từng user trong nhóm thỏa mãn.<br>• Lấy user có số lượng task đang chờ nhỏ nhất (Min Pending Steps).<br>• Nếu số lượng bằng nhau: Sắp xếp theo `username ASC` (hoặc `created_at ASC`) để đảm bảo tính tất định (Deterministic). |
| **Điểm 4** | Giao diện cấu hình quy trình ở Sprint 2 | **Form đầy đủ + Có đếm người phù hợp** | • Xây dựng Form cấu hình bước duyệt (Thêm, Sửa, Sắp xếp thứ tự bước).<br>• Khi chọn Phòng ban + Vai trò (hoặc Người cụ thể), giao diện gọi API tính toán và hiển thị ngay dòng thông tin: `✓ Hiện có N nhân sự phù hợp sẵn sàng tiếp nhận`.<br>• Nếu `N = 0`: Hiển thị cảnh báo màu vàng/đỏ chặn lưu quy trình để tránh nghẽn tắc hồ sơ trong tương lai. |
| **Điểm 5** | Xử lý khi hồ sơ không được duyệt | **Giao diện có 2 nút: 'Yêu cầu chỉnh sửa' & 'Từ chối'** | • **Nút 'Yêu cầu chỉnh sửa' (RevisionRequested):** Bắt buộc nhập lý do; hồ sơ quay về cho người lập, mở khóa các trường thông tin để chỉnh sửa và gửi duyệt lại.<br>• **Nút 'Từ chối' (Rejected):** Bắt buộc nhập lý do; hồ sơ bị chấm dứt (terminal state), khóa vĩnh viễn, muốn tiếp tục phải nhân bản/tạo hồ sơ mới (CTR-04, APR-04). |
| **Điểm 6** | Số lượng quy trình áp dụng cho mỗi loại hồ sơ | **6-A** *(Đúng 1 quy trình Active cho mỗi loại hồ sơ)* | • Trong Sprint 2: Mỗi loại hồ sơ (`Contract`, `Addendum`, `PriceList`, `PaymentStatement`) chỉ kích hoạt duy nhất **1 quy trình chuẩn** (`is_active = true`).<br>• Ràng buộc cơ sở dữ liệu: Partial Unique Index `uq_workflow_definitions_entity_type_active` đã chặn việc kích hoạt trùng quy trình. |

---

## 🔒 2. Quy tắc Sinh mã Tự động: Mã Khách hàng & Mã Hợp đồng

### 2.1. Yêu cầu nghiệp vụ cốt lõi
- **Tuyệt đối không để người dùng tự gõ mã:** Loại bỏ hoàn toàn ô nhập text tự do mã khách hàng và mã hợp đồng trên màn hình tạo mới nhằm tránh trùng lặp, sai quy ước hoặc nhập ký tự đặc biệt.
- **Hiển thị Read-only:** Mã tự sinh được hiển thị trên giao diện ngay khi mở Form tạo mới (hoặc hiển thị nhãn `[Hệ thống tự sinh khi lưu]`) để người dùng dễ theo dõi nhưng ở trạng thái **Disabled / Read-only**.

### 2.2. Định dạng mã chuẩn hóa

| Đối tượng | Quy tắc định dạng | Ví dụ hiển thị | Cơ chế sinh mã |
| :--- | :--- | :--- | :--- |
| **Mã Khách hàng** | `KH-YYYY-XXXX` *(hoặc `CUST-YYYY-XXXX`)* | `KH-2026-0001` | Lấy theo năm hiện tại + Chuỗi sequence tự tăng 4 chữ số trên database |
| **Mã Hợp đồng** | `HĐ-YYYY-XXXX` | `HĐ-2026-0007` | Lấy theo năm hiện tại + Chuỗi sequence tự tăng 4 chữ số trên database |
| **Mã Phụ lục HĐ** | `PL-HĐ-YYYY-XXXX-NN` | `PL-HĐ-2026-0007-01` | Ghép theo Mã Hợp đồng gốc + Số thứ tự phụ lục 2 chữ số (`01`, `02`...) |

### 2.3. Hướng dẫn sửa đổi trên giao diện
1. **Tại `CustomerForm.tsx`:**
   - Ẩn nút "Gợi ý mã" (`Sparkles`).
   - Khóa ô `customer-code` (`disabled={true}`, nền xám nhạt `#F3F4F6`, icon ổ khóa `Lock`).
   - Bổ sung huy hiệu: `Hệ thống tự cấp mã`.
2. **Tại `ContractForm.tsx`:**
   - Xóa `onChange={(e) => setCode(e.target.value)}` tại ô Số hợp đồng (dòng 1235).
   - Đặt `readOnly={true}` hoặc `disabled={true}`, chỉ cho phép xem mã đã sinh.

---

## 👥 3. Điều chỉnh Giao diện Chi tiết Khách hàng (Customer Detail)

### 3.1. Các điểm cần điều chỉnh
- **Loại bỏ 2 Tab thừa:** Bỏ tab **"Bảng giá"** (`pricing`) và tab **"Bảng thanh toán"** (`payments`) trong component [CustomerDetail.tsx](file:///d:/Hocki7/PT%20HTTT%20Hi%E1%BB%87n%20%C4%91%E1%BA%A1i/%C4%90%E1%BB%93%20%C3%A1n/QTKD_PRJ/src/Web/src/components/CustomerDetail.tsx).

### 3.2. Lý do kiến trúc & nghiệp vụ
1. **Ranh giới phân hệ rõ ràng (Modular Monolith Boundaries):**
   - Khách hàng là đối tượng đối tác pháp lý tĩnh (tên, MST, địa chỉ, người đại diện).
   - Biểu giá không thuộc sở hữu trực tiếp của Khách hàng mà thuộc phân hệ `Pricing` và được gắn theo từng Hợp đồng cụ thể.
   - Bảng thanh toán thuộc phân hệ `Payments`, được tính toán đối soát định kỳ theo Sản lượng khai thác thực tế và Biểu giá.
2. **Tránh nhiễu thông tin:** Việc nhét 2 tab rỗng placeholder vào chi tiết khách hàng gây hiểu nhầm cho người dùng và vi phạm đặc tả Figma Section 3.3.

### 3.3. Cấu trúc Tab sau khi chuẩn hóa
Giao diện chi tiết khách hàng sau khi tinh gọn sẽ gồm đúng 3 tab mạch lạc:
1. **Thông tin chung (Overview):** Hồ sơ doanh nghiệp, thông tin thuế, người đại diện pháp luật, người liên hệ.
2. **Hợp đồng liên kết (Contracts):** Danh sách các hợp đồng logistics đã ký và đang xử lý của khách hàng này, có nút chuyển nhanh đến tạo hợp đồng mới.
3. **Lịch sử hoạt động (History):** Nhật ký tạo mới, cập nhật thông tin và thay đổi trạng thái (Hoạt động / Tạm ngưng kèm lý do).

---

## 📜 4. Đặc tả Nghiệp vụ & Giao diện Mục Phụ lục Hợp đồng (Contract Addenda)

### 4.1. Thêm Phụ lục khi nào? (Trước hay Sau khi duyệt Hợp đồng?)

> [!IMPORTANT]
> **KẾT LUẬN NGHIỆP VỤ & PHÁP LÝ:**  
> **Chỉ được tạo Phụ lục hợp đồng khi Hợp đồng chính ĐÃ ĐƯỢC DUYỆT VÀ CÓ HIỆU LỰC (`Approved` hoặc `Active`)!**

**Lý giải chi tiết:**
- Khi hợp đồng đang ở trạng thái Nháp (`Draft`) hoặc Đang trình duyệt (`UnderReview`), hợp đồng chính chưa hề có giá trị pháp lý ràng buộc. Do đó, về mặt pháp lý không thể phát sinh "văn bản sửa đổi, bổ sung" cho một hợp đồng chưa tồn tại hiệu lực.
- Nếu trong quá trình lập hợp đồng ban đầu có các tài liệu kỹ thuật, đơn giá chi tiết, danh mục bến bãi, tất cả phải được đưa vào **Nội dung hợp đồng chính** hoặc đính kèm dưới dạng **Tệp đính kèm hợp đồng (Contract Attachments)** ở Bước 3 của Wizard.
- Khi hợp đồng chính đã `Approved` / `Active`, trong quá trình thực thi có phát sinh thay đổi (tăng/giảm giá bốc xếp, gia hạn thêm 1 năm, mở rộng thêm kho ICD mới...), nhân viên mới bấm nút **"Tạo phụ lục"**.
- Bản thân Phụ lục hợp đồng khi tạo ra cũng là một thực thể cần được phê duyệt độc lập (đi qua Workflow `Addendum`) trước khi chính thức áp dụng!

---

### 4.2. Mục Phụ lục Hợp đồng cần có những thông tin gì?

Trên giao diện chi tiết hợp đồng (Tab "Phụ lục hợp đồng"), cần hiển thị đầy đủ các thông tin sau:

```
+-----------------------------------------------------------------------------------------------------------------+
|  MỤC: PHỤ LỤC HỢP ĐỒNG (Liên kết HĐ: HĐ-2026-0007)                                    [+ Tạo phụ lục mới]       |
+-----------------------------------------------------------------------------------------------------------------+
| Mã phụ lục   | Loại điều chỉnh     | Ngày hiệu lực | Thời hạn mới | Trích yếu nội dung   | File đính kèm | Trạng thái |
+--------------+---------------------+---------------+--------------+----------------------+---------------+------------+
| PLHD-0007-01 | Gia hạn thời hạn    | 01/01/2027    | 31/12/2027   | Gia hạn HĐ thêm 1 năm| 📎 scan_pl.pdf| [Hiệu lực] |
| PLHD-0007-02 | Điều chỉnh đơn giá  | 15/06/2027    | —            | Tăng 5% cước bốc dỡ  | 📎 pl_gia.pdf | [Chờ duyệt]|
+-----------------------------------------------------------------------------------------------------------------+
```

#### Bảng chi tiết các trường thông tin của Phụ lục:
1. **Mã phụ lục (`code`):** Tự sinh dạng `PL-[Mã HĐ]-NN` (ví dụ: `PLHD-2026-0007-01`).
2. **Loại điều chỉnh (`change_type`):** Lựa chọn 1 trong 4 nhóm theo enum `AddendumChangeType`:
   - `PriceChange` (Điều chỉnh đơn giá dịch vụ)
   - `ExtendTerm` (Gia hạn thời gian hiệu lực hợp đồng)
   - `PaymentTerms` (Thay đổi phương thức / điều khoản thanh toán)
   - `AddService` (Bổ sung hạng mục / dịch vụ cảng, bãi mới)
3. **Ngày bắt đầu hiệu lực (`effective_from`):** Ngày phụ lục chính thức có hiệu lực áp dụng.
4. **Ngày kết thúc mới (`new_effective_to`):** Bắt buộc nhập nếu loại điều chỉnh là `ExtendTerm` (phải lớn hơn `effective_to` cũ của hợp đồng).
5. **Điều khoản thanh toán mới (`new_payment_terms`):** Bắt buộc nhập nếu loại điều chỉnh là `PaymentTerms`.
6. **Nội dung / Căn cứ điều chỉnh (`description`):** Tóm tắt lý do phát sinh phụ lục (tối đa 1000 ký tự).
7. **Tệp văn bản scan đính kèm (`attachments`):** File PDF/Scan có chữ ký hai bên (bắt buộc trước khi submit).
8. **Trạng thái phụ lục (`status`):** `Draft` (Nháp) $\rightarrow$ `UnderReview` (Đang duyệt) $\rightarrow$ `Approved` (Đã duyệt) $\rightarrow$ `Active` (Hiệu lực).
9. **Người tạo & Ngày tạo:** Lưu vết kiểm toán kiểm soát nội bộ.

---

### 4.3. Quy trình thêm phụ lục trên giao diện
1. Người dùng mở xem chi tiết một hợp đồng có trạng thái `Approved` hoặc `Active`.
2. Chuyển sang Tab **"Phụ lục hợp đồng"** $\rightarrow$ Nút **"Tạo phụ lục mới"** sáng lên (Disabled nếu hợp đồng đang là `Draft`, `UnderReview` hoặc `Cancelled`).
3. Nhấp nút **"Tạo phụ lục mới"** $\rightarrow$ Mở Popup Modal tạo phụ lục:
   - Hệ thống tự điền Số HĐ gốc và Mã phụ lục tự sinh.
   - Người dùng chọn Loại điều chỉnh $\rightarrow$ Form tự động hiển thị các ô nhập liệu tương ứng (ví dụ: chọn Gia hạn thì hiện ô chọn Ngày kết thúc mới).
   - Nhập nội dung điều chỉnh và tải lên văn bản phụ lục scan.
   - Bấm **"Lưu nháp"** hoặc **"Lưu & Gửi trình duyệt"**.

---

## 🔍 5. Báo cáo Rà soát Sai sót & Bất cập trên Giao diện Hiện tại (UI Audit Report)

Sau khi rà soát toàn bộ các component giao diện React trong thư mục `src/Web/src`, dưới đây là danh sách **8 sai sót và bất cập cần khắc phục**:

```mermaid
pie title Phân loại mức độ ưu tiên lỗi UI
    "P0 - Nghiêm trọng (Chặn luồng nghiệp vụ)": 2
    "P1 - Trung bình (Ảnh hưởng trải nghiệm & logic)": 4
    "P2 - Góp ý tối ưu (Hoàn thiện chuyên nghiệp)": 2
```

### Chi tiết các sai sót:

| STT | Vị trí phát hiện | Vấn đề sai sót / Bất cập | Mức độ | Giải pháp khắc phục đề xuất |
| :---: | :--- | :--- | :---: | :--- |
| **1** | `Sidebar.tsx` & `AppShell.tsx` | **Menu "Phê duyệt" (`/approvals`) bị rỗng:** Menu có mục Phê duyệt nhưng routing đang trỏ vào `ModulePlaceholder`, người dùng không có màn hình duyệt hồ sơ tập trung. | **P0** | Xây dựng trang `ApprovalsPage.tsx` đóng vai trò **Hộp thư đến phê duyệt (Approvals Inbox)**: Liệt kê các hồ sơ (Hợp đồng, Bảng giá, Bảng thanh toán) được phân công đích danh cho user đang đăng nhập. |
| **2** | `ContractForm.tsx` (dòng 402) | **Vi phạm kiểm tra quyền duyệt APR-01:** Hiển thị nút "Phê duyệt" / "Từ chối" cho bất kỳ ai mở hồ sơ `UnderReview`, kể cả nhân viên kinh doanh không có thẩm quyền. | **P0** | Bổ sung điều kiện kiểm tra: Chỉ hiển thị nút Duyệt/Từ chối khi `currentUser.id === contract.currentAssigneeUserId` (khớp chính xác người được gán của bước hiện tại). |
| **3** | `ContractForm.tsx` (dòng 1235) | **Mã hợp đồng và mã khách hàng cho phép gõ tự do:** Người dùng có thể sửa mã hoặc gõ mã sai quy ước. | **P1** | Đặt thuộc tính `disabled={true}` / `readOnly={true}` cho ô nhập mã; hệ thống tự sinh mã theo sequence chuẩn. |
| **4** | `ContractForm.tsx` | **Cho phép chọn khách hàng bị "Tạm ngưng" khi tạo hợp đồng:** Dropdown khách hàng hiện lấy toàn bộ, chưa lọc bỏ khách hàng `Suspended`. | **P1** | Lọc danh sách khách hàng trong dropdown: `customers.filter(c => c.status === 'Active')`. Khách hàng bị tạm ngưng sẽ bị ẩn hoặc làm mờ kèm nhãn cảnh báo. |
| **5** | `ContractForm.tsx` (dòng 75) | **Giá trị hợp đồng chưa có định dạng tiền tệ khi gõ:** Ô nhập `contractValue` là input số thường, người dùng nhập số tiền lớn (ví dụ 1 tỷ) rất dễ nhầm số 0. | **P1** | Bổ sung component `CurrencyInput` tự động hiển thị dấu phẩy phân tách hàng nghìn (`1,000,000,000 đ`) và hiển thị dòng chữ đọc số tiền bằng chữ (Một tỷ đồng). |
| **6** | `CustomerDetail.tsx` (dòng 40) | **Chứa 2 tab rỗng Bảng giá và Bảng thanh toán:** Tab không có dữ liệu thực tế và sai ranh giới phân hệ. | **P1** | Xóa bỏ 2 tab `pricing` và `payments` khỏi mảng `DETAIL_TABS` như đã thống nhất ở Mục 3. |
| **7** | `ContractForm.tsx` (dòng 870) | **Tệp đính kèm hợp đồng chưa có nút Tải về (Download):** Sau khi tải file lên và lưu, danh sách file chỉ hiển thị tên và dung lượng, không thể bấm tải về xem lại. | **P2** | Bổ sung nút "Tải tệp" / "Xem trực tiếp" liên kết đến endpoint `/api/v1/contracts/{id}/attachments/{attId}/download`. |
| **8** | `AppShell.tsx` (dòng 33) | **Thông báo (Notifications) trên Header là dữ liệu giả lập (hardcoded):** Chưa cập nhật theo thời gian thực khi có hồ sơ mới cần duyệt. | **P2** | Kết nối chuông thông báo với API Notification / SignalR để nhận thông báo real-time khi hồ sơ được chuyển bước. |

---

## 📋 6. Kế hoạch Phân công Triển khai Sprint 2

Để hoàn thành các nội dung đã thống nhất trên, nhóm phân chia đầu việc cụ thể như sau:

| Thành viên | Nhiệm vụ chính trong Sprint 2 | Các file phụ trách chính |
| :--- | :--- | :--- |
| **Huy** *(Workflow Specialist)* | • Cài đặt thuật toán chọn người duyệt Least Loaded (3-A) trong `WorkflowEngine`.<br>• Cài đặt logic gán 1 người cụ thể (2-A) và kiểm tra quyền duyệt APR-01.<br>• Viết API đếm số người phù hợp cho bước duyệt (`GET /api/v1/workflow/count-assignees`). | `WorkflowEntities.cs`<br>`WorkflowEngine.cs`<br>`WorkflowController.cs` |
| **Hiệu** *(DB & Sequences)* | • Tạo Sequence và Service sinh mã tự động cho Khách hàng (`KH-YYYY-XXXX`) và Hợp đồng (`HĐ-YYYY-XXXX`).<br>• Hoàn thiện Schema và Migration cho Phụ lục hợp đồng (`contract_addenda`). | `CustomerNumberService.cs`<br>`ContractNumberService.cs`<br>`ContractsDbContext.cs` |
| **Hảo** *(Frontend Lead)* | • Bỏ 2 tab Bảng giá & Thanh toán trong `CustomerDetail.tsx`.<br>• Khóa mã tự sinh trên Form Khách hàng và Hợp đồng.<br>• Xây dựng màn hình Hộp thư phê duyệt tập trung (`ApprovalsPage.tsx`).<br>• Hoàn thiện Tab Phụ lục hợp đồng & Modal tạo phụ lục trong `ContractForm.tsx`. | `CustomerDetail.tsx`<br>`CustomerForm.tsx`<br>`ContractForm.tsx`<br>`ApprovalsPage.tsx` |
| **Hoàng** *(Business Logic Lead)* | • Viết API Quản lý Phụ lục Hợp đồng (CRUD & Submit Addendum).<br>• Viết Unit Test và Integration Test cho luồng tạo phụ lục khi HĐ đã duyệt.<br>• Rà soát State Machine của Hợp đồng khi có phụ lục gia hạn/đổi giá. | `ContractService.cs`<br>`AddendumService.cs`<br>`ContractUnitTests.cs` |
| **Dũng** *(DevOps & Infrastructure)* | • Bổ sung Permission mới cho Workflow Sprint 2.<br>• Tối ưu Docker và kết nối Notification Hub cho chuông thông báo phê duyệt.<br>• Review bảo mật API duyệt hồ sơ. | `IdentityModule`<br>`NotificationHub`<br>`docker-compose.yml` |

---
*Tài liệu này là căn cứ kỹ thuật chính thức cho Sprint 2. Mọi thắc mắc và đề xuất phát sinh cần được thảo luận và cập nhật trực tiếp vào tài liệu này.*