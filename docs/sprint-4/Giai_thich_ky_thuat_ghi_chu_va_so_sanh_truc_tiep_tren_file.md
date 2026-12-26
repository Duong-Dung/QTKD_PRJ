# Giải thích kỹ thuật: Ghi chú, ghim vùng chỉnh sửa và đối chiếu song song trực tiếp trên tệp đính kèm

Tài liệu này giải thích chi tiết cách nhóm triển khai tính năng **xem trực tiếp, ghim chấm / khoanh vùng ghi chú cần chỉnh sửa ngay trên file PDF hoặc ảnh**, kết hợp **quản lý phiên bản (`v1 → v2`) và đối chiếu 2 file song song** cho cả **Hợp đồng** và **Phụ lục hợp đồng**.

---

## 1. Bài toán và lý do chọn giải pháp

### Vì sao không dùng `<iframe>` mặc định hoặc sửa trực tiếp binary PDF?
1. **`<iframe>` mặc định không cho tương tác:** Trình duyệt tự render PDF bằng plugin riêng bên trong sandbox của `<iframe>`, nên JavaScript bên ngoài không bắt được sự kiện click hay kéo chuột để đánh dấu vị trí sai.
2. **Sửa thẳng binary PDF (nhúng annotation vào file gốc) gây rủi ro:**
   - Làm thay đổi nội dung byte của file scan gốc → thay đổi mã băm `SHA-256` (`checksum`), xung đột với yêu cầu toàn vẹn tài liệu và **chữ ký số (`ESign`)**.
   - Khó hiển thị lại lịch sử ai góp ý lúc nào, trạng thái đã xử lý hay chưa.
3. **Vấn đề xác thực JWT:** Thẻ `<img src="/api/...">` hoặc `<iframe src="/api/...">` không tự đính kèm header `Authorization: Bearer <token>`, nên sẽ bị API trả về `401 Unauthorized`.

### Hướng giải quyết được chọn (Overlay tọa độ `%` + Versioning)
- **Giữ nguyên file scan gốc** (không đụng 1 byte nào, `checksum` luôn giữ nguyên).
- **Tải file qua `fetch` có JWT → `Blob`**, kết xuất PDF bằng thư viện **`pdfjs-dist` v6** lên thẻ `<canvas>` (hoặc ảnh lên `<img>`).
- **Đặt một lớp overlay trong suốt phủ khít lên trên `<canvas>` / `<img>`** để người duyệt click **ghim chấm** hoặc kéo chuột **khoanh vùng** theo **tọa độ phần trăm (`0% → 100%`)**.
- **Lưu toàn bộ ghi chú vào PostgreSQL** (`public.attachment_annotations`), tách biệt khỏi file vật lý.
- Khi người lập hồ sơ sửa xong, dùng **phiên bản mới (`v2`)** thay thế `v1` (`is_superseded = true`) thay vì xóa file cũ, để người duyệt **mở 2 file song song** kiểm tra đối chiếu dễ dàng.

---

## 2. Luồng hoạt động tổng thể

```mermaid
flowchart TD
    A["Người lập hồ sơ tải tệp gốc v1 (PDF / JPG / PNG)"] --> B["Gửi duyệt hồ sơ"]
    B --> C["Người duyệt mở modal Xem & Ghi chú (WorkflowReviewPage)"]
    C --> D["Click ghim chấm / kéo khoanh vùng sai lệch trên trang"]
    D --> E["Lưu ghi chú vào bảng attachment_annotations"]
    E --> F["Bấm 'Đưa N ghi chú vào Yêu cầu chỉnh sửa'"]
    F --> G["Ghi tóm tắt vào workflow_history.comment & trả về RevisionRequested"]
    G --> H["Người lập hồ sơ mở v1 xem đúng vị trí #1, #2... cần sửa"]
    H --> I["Bấm 'Bản mới (v2)' -> tải tệp đã sửa kèm ChangeNote"]
    I --> J["v1 giữ nguyên (is_superseded = true) + v2 thành tài liệu chính"]
    J --> K["Gửi duyệt lại"]
    K --> L["Người duyệt bấm 'So sánh với v1' -> xem 2 file song song"]
```

---

## 3. Thiết kế Cơ sở dữ liệu (PostgreSQL & EF Core)

### 3.1. Bảng mới `public.attachment_annotations`
Migration: `src/Api/Migrations/20261226234500_AddAttachmentAnnotations.cs`

| Cột | Kiểu dữ liệu | Ý nghĩa |
|---|---|---|
| `id` | `uuid` (PK) | Khóa chính UUID v7 |
| `attachment_id` | `uuid` (FK) | Trỏ tới `contract_attachments.id` (`ON DELETE CASCADE`) |
| `contract_id` | `uuid` | Mã hợp đồng cha (để truy vấn/đếm nhanh theo hợp đồng) |
| `addendum_id` | `uuid` (nullable) | Có giá trị nếu là tệp của phụ lục; `NULL` nếu là tệp hợp đồng |
| `workflow_instance_id` | `uuid` (nullable) | Gắn với lần trình duyệt đang xem (nếu có) |
| `page_number` | `integer` | Số trang chứa ghi chú (`>= 1`; với ảnh luôn là `1`) |
| `pos_x`, `pos_y` | `numeric(6,3)` | Tọa độ góc trái trên hoặc tâm điểm ghim tính theo `%` (`0 → 100`) |
| `width`, `height` | `numeric(6,3)` (nullable) | Kích thước vùng khoanh theo `%`; `NULL` nếu chỉ ghim 1 điểm |
| `content` | `varchar(1000)` | Nội dung góp ý / sai lệch cần sửa |
| `status` | `varchar(20)` | `Open` (Cần sửa) hoặc `Resolved` (Đã xử lý) |
| `author_user_id`, `author_name` | `uuid`, `varchar(200)` | Người tạo ghi chú (lưu sẵn tên hiển thị để tránh join chéo module) |
| `resolved_by_user_id`, `resolved_by_name`, `resolved_at` | nullable | Người và thời điểm đánh dấu đã xử lý |
| `created_at`, `updated_at`, `created_by`, `updated_by`, `xmin` | chuẩn `AuditableEntity` | Theo dõi tạo/sửa và concurrency token PostgreSQL |

**Ràng buộc bảo vệ dữ liệu (CHECK constraints):**
- `ck_attachment_annotations_page_positive`: `page_number >= 1`
- `ck_attachment_annotations_pos_x`: `pos_x >= 0 AND pos_x <= 100`
- `ck_attachment_annotations_pos_y`: `pos_y >= 0 AND pos_y <= 100`
- `ck_attachment_annotations_width`: `width IS NULL OR (width > 0 AND width <= 100)`
- `ck_attachment_annotations_height`: `height IS NULL OR (height > 0 AND height <= 100)`

### 3.2. Mở rộng bảng `public.contract_attachments` (Quản lý phiên bản)
Migration: `src/Api/Migrations/20261227001000_AddAttachmentVersioning.cs`

| Cột mới | Kiểu dữ liệu | Ý nghĩa |
|---|---|---|
| `version` | `integer` (default `1`) | Số phiên bản tệp (`1, 2, 3...`), có CHECK `version >= 1` |
| `previous_attachment_id` | `uuid` (nullable, self-FK) | Trỏ tới tệp phiên bản trước (`ON DELETE SET NULL`) |
| `is_superseded` | `boolean` (default `false`) | `true` nếu đã bị bản mới hơn thay thế (vẫn giữ lại để đối chiếu) |
| `change_note` | `varchar(1000)` (nullable) | Mô tả người lập hồ sơ đã sửa những gì ở phiên bản mới |

---

## 4. Thiết kế API Backend

### 4.1. `AttachmentAnnotationsController`
File: `src/Api/Controllers/AttachmentAnnotationsController.cs`

Hỗ trợ song song route cho cả **Hợp đồng** và **Phụ lục**:

| Phương thức | Route | Chức năng |
|---|---|---|
| `GET` | `/api/v1/contracts/{contractId}/annotation-counts?addendumId=` | Đếm số ghi chú `Open` theo từng `attachmentId` (hiển thị badge mà không bị N+1 request) |
| `GET` | `.../attachments/{attachmentId}/annotations` | Lấy danh sách ghi chú sắp theo `page_number`, `created_at` |
| `POST` | `.../attachments/{attachmentId}/annotations` | Tạo điểm ghim hoặc vùng khoanh mới |
| `PATCH` | `.../attachments/{attachmentId}/annotations/{annotationId}/status` | Đổi trạng thái `Open` ↔ `Resolved` |
| `DELETE` | `.../attachments/{attachmentId}/annotations/{annotationId}` | Xóa ghi chú (chỉ tác giả hoặc `ADMIN`) |

**Phân quyền (`CanAccessAsync`):** Cho phép chủ hợp đồng, chủ phụ lục, `ADMIN`, `MANAGER`, hoặc người từng/đang được giao duyệt hồ sơ đó trong bảng `workflow_step_instances`.

### 4.2. `ContractAttachmentsController` (API tạo phiên bản mới)
File: `src/Api/Controllers/ContractAttachmentsController.cs`

| Phương thức | Route | Chức năng |
|---|---|---|
| `POST` | `/api/v1/contracts/{contractId}/attachments/{attachmentId}/new-version` | Tải bản `v(N+1)` thay thế tệp hợp đồng (chỉ khi `Draft` hoặc `RevisionRequested`) |
| `POST` | `/api/v1/contracts/{contractId}/addenda/{addendumId}/attachments/{attachmentId}/new-version` | Tải bản `v(N+1)` thay thế tệp phụ lục |

Khi nhận file mới (`multipart/form-data` gồm `File` và `ChangeNote`):
1. Kiểm tra định dạng bằng **magic bytes (signature)**, không tin mỗi phần mở rộng file (`%PDF-`, header PNG, header JPEG).
2. Lưu file mới ra ổ đĩa ngoài webroot + tính `SHA-256 checksum`.
3. Đánh dấu bản cũ `IsSuperseded = true`, `IsMainDocument = false`.
4. Lưu bản mới với `Version = old.Version + 1`, `PreviousAttachmentId = old.Id`, kế thừa `IsMainDocument` từ bản cũ.
5. `GET` danh sách tệp sắp xếp `IsSuperseded ASC, CreatedAt DESC` để bản hiện hành luôn đứng trước.

---

## 5. Kỹ thuật triển khai trên Frontend

### 5.1. Kết xuất PDF bằng `pdfjs-dist` v6 (không cần CDN)
Thư viện `pdfjs-dist` được cài trực tiếp trong `src/Web/package.json`. Worker được import dạng asset cục bộ của Vite:

```ts
import * as pdfjsLib from 'pdfjs-dist';
import pdfWorkerUrl from 'pdfjs-dist/build/pdf.worker.min.mjs?url';

pdfjsLib.GlobalWorkerOptions.workerSrc = pdfWorkerUrl;
```

- File được tải bằng hàm `downloadWorkflowAttachment()` có kèm JWT token về dạng `Blob`, sau đó chuyển sang `Uint8Array` đưa vào `pdfjsLib.getDocument({ data })`.
- Khi vẽ trang lên `<canvas>`, nhân thêm `devicePixelRatio` (tối đa `2`) để chữ sắc nét trên màn hình HiDPI.
- Khi đổi trang hoặc đóng modal, luôn dọn tài nguyên:
  - `renderTask.cancel()` trước khi vẽ trang mới (tránh lỗi vẽ đè).
  - `loadingTask.destroy()` khi đóng modal (theo API của `pdfjs-dist` v6).
  - `URL.revokeObjectURL(objectUrl)` với file ảnh để tránh rò rỉ bộ nhớ.

### 5.2. Công thức tọa độ phần trăm (`%`) — phóng to/thu nhỏ không bao giờ lệch
Nếu lưu tọa độ bằng pixel (`px`), khi zoom từ `100%` lên `150%` hoặc mở trên màn hình khác kích thước thì chấm ghim sẽ bị lệch khỏi chữ.

Do đó, ta quy đổi vị trí chuột sang **tỉ lệ phần trăm theo kích thước khung overlay phủ đúng trên `<canvas>`/`<img>`**:

```ts
const rect = overlayRef.current.getBoundingClientRect();
const xPct = ((clientX - rect.left) / rect.width) * 100;
const yPct = ((clientY - rect.top) / rect.height) * 100;
```

Khi hiển thị lại, đặt CSS theo `%`:
```css
left: 24.5%;
top: 18.2%;
width: 31.0%;
height: 4.8%;
```
Nhờ vậy, dù zoom `50%` hay `220%`, mở trên laptop hay màn hình rời, khung khoanh vẫn bám chặt đúng vị trí câu chữ.

### 5.3. Phân biệt "Click ghim điểm" và "Kéo chuột khoanh vùng"
- Khi nhấn chuột (`onMouseDown`): ghi nhớ `(startX, startY)`.
- Khi di chuột (`onMouseMove`): vẽ khung xem trước màu vàng nhạt theo vị trí hiện tại.
- Khi thả chuột (`onMouseUp`):
  - Nếu chiều rộng `dx >= 1.5%` **và** chiều cao `dy >= 1.5%` → lưu dạng **vùng khoanh** (`posX, posY, width, height`).
  - Ngược lại → lưu dạng **điểm ghim** (`posX, posY`, `width = null, height = null`).

### 5.4. Kết nối với luồng "Yêu cầu chỉnh sửa"
Trong `DocumentAnnotationModal.tsx`, khi người duyệt có quyền quyết định (`canDecide`) và có ghi chú `Open`, thanh bên phải hiển thị nút **Đưa N ghi chú vào Yêu cầu chỉnh sửa**. Khi bấm:
- Frontend gom các ghi chú `Open` thành chuỗi có cấu trúc:
  ```text
  Cần chỉnh sửa tệp "HopDong_0007.pdf" (2 điểm đánh dấu):
  - Trang 1 (#1): Sai đơn giá container 20ft
  - Trang 2 (#2): Thiếu điều khoản thanh toán
  ```
- Tự động điền sẵn (tối đa 1000 ký tự) vào hộp thoại **Yêu cầu chỉnh sửa** trên `WorkflowReviewPage.tsx` để lưu vào `workflow_history.comment`.

### 5.5. Đối chiếu 2 file song song (`DocumentCompareModal.tsx`)
- Bố cục chia đôi màn hình (`grid-cols-1 lg:grid-cols-2`):
  - **Cột trái (`Bản cũ v1`):** hiển thị file cũ kèm toàn bộ các ghim/vùng khoanh `#1, #2...` từ lần duyệt trước (chế độ chỉ đọc).
  - **Cột phải (`Bản mới v2`):** hiển thị file mới kèm dòng mô tả `Đã cập nhật: <changeNote>`.
- **Đồng bộ trang (`syncPages`):** mặc định bật — bấm sang trang 2 ở một bên thì bên kia tự lật sang trang 2 theo; có nút tắt nếu hai bản lệch số trang.
- **Thanh tóm tắt dưới cùng:** liệt kê toàn bộ yêu cầu chỉnh sửa trên bản cũ; bấm vào từng mục sẽ tự nhảy đúng trang và làm nổi bật ghim tương ứng.

---

## 6. Danh sách file mã nguồn liên quan

| Tầng | File | Vai trò |
|---|---|---|
| Entity | `src/Modules/Contracts/Entities/ContractEntities.cs` | Entity `AttachmentAnnotation`, `AnnotationStatus`, 4 cột versioning của `ContractAttachment` |
| EF Config | `src/Modules/Contracts/Persistence/Configurations/AttachmentAnnotationConfiguration.cs` | Cấu hình bảng `attachment_annotations` |
| EF Config | `src/Modules/Contracts/Persistence/Configurations/ContractAttachmentConfiguration.cs` | Cấu hình versioning trên `contract_attachments` |
| Migration | `src/Api/Migrations/20261226234500_AddAttachmentAnnotations.cs` | Tạo bảng `attachment_annotations` |
| Migration | `src/Api/Migrations/20261227001000_AddAttachmentVersioning.cs` | Thêm cột phiên bản vào `contract_attachments` |
| API | `src/Api/Controllers/AttachmentAnnotationsController.cs` | CRUD ghi chú + đếm số ghi chú `Open` |
| API | `src/Api/Controllers/ContractAttachmentsController.cs` | Upload phiên bản mới (`new-version`), giữ bản cũ |
| Frontend API | `src/Web/src/services/annotationService.ts` | Gọi API ghi chú trên tệp |
| Frontend API | `src/Web/src/services/contractService.ts` | Mapping versioning + `uploadNewAttachmentVersion` |
| Component | `src/Web/src/components/DocumentAnnotationModal.tsx` | Xem PDF/ảnh bằng `pdfjs-dist`, ghim chấm / khoanh vùng |
| Component | `src/Web/src/components/UploadNewVersionModal.tsx` | Form tải bản cập nhật (`v2, v3...`) kèm ghi chú thay đổi |
| Component | `src/Web/src/components/DocumentCompareModal.tsx` | Xem đối chiếu 2 file song song có đồng bộ trang |
| Màn hình | `src/Web/src/pages/WorkflowReviewPage.tsx` | Duyệt hợp đồng & phụ lục: xem, ghim, gửi yêu cầu sửa, so sánh `v1 ↔ v2` |
| Màn hình | `src/Web/src/components/ContractForm.tsx` | Tab **Tệp đính kèm** của hợp đồng |
| Màn hình | `src/Web/src/components/ContractAddendaTab.tsx` | Cột **Tệp đính kèm** của phụ lục |

---

## 7. Gợi ý trả lời ngắn gọn khi bảo vệ đồ án

Nếu giảng viên hỏi: *"Tại sao nhóm lại lưu tọa độ ghi chú ra bảng riêng và giữ lại file cũ thay vì sửa thẳng file PDF?"*

> **"Thưa thầy, nhóm giữ nguyên file scan gốc và phủ lớp overlay tọa độ theo `%` bằng `pdfjs-dist` vì 3 lý do:**
> 1. **Bảo toàn tính toàn vẹn dữ liệu** (không làm đổi mã băm `SHA-256` phục vụ ký số ở giai đoạn sau).
> 2. **Hiển thị nhất quán** ở mọi mức zoom và kích thước màn hình nhờ lưu tọa độ phần trăm.
> 3. **Hỗ trợ truy vết và đối chiếu trực quan** qua cơ chế phiên bản `v1 → v2` (`is_superseded`), giúp người duyệt đặt bản cũ (có các điểm khoanh `#1, #2`) cạnh bản mới (có ghi chú cập nhật) để kiểm tra nhanh trước khi phê duyệt."
