# Hướng dẫn chạy giao diện Task 52 và Task 56

Tài liệu dành cho thành viên muốn chạy và kiểm tra giao diện **Hồ sơ cần tôi xử lý** (Task 52) và **Trang duyệt hồ sơ** (Task 56).

## 1. Giao diện có gì?

- **Task 52 — Hồ sơ cần tôi xử lý:** danh sách các bước `Pending` được giao cho tài khoản hiện tại; lọc loại hồ sơ, phân trang, trạng thái rỗng và mở chi tiết khi chọn một dòng. Số hồ sơ trên menu Phê duyệt lấy từ `totalCount` của inbox không lọc loại.
- **Task 56 — Trang duyệt hồ sơ:** xem thông tin hợp đồng/phụ lục, tệp đính kèm và timeline; thực hiện Duyệt, Yêu cầu chỉnh sửa hoặc Từ chối. Từ chối cần xác nhận; hai thao tác từ chối/yêu cầu chỉnh sửa bắt buộc có lý do.
- Nếu thao tác không được phép (`403`) hoặc hồ sơ đã đổi/được xử lý (`409`), giao diện hiện thông báo và làm mới thông tin thay vì giả định thao tác thành công.

Các API được tích hợp và quy tắc nghiệp vụ xem tại [TASK-51 — Inbox API](./task51-workflow-inbox-api-guide.md) và [TASK-53 — Decision API](./task53-workflow-decision-api-guide.md).

## 2. Yêu cầu môi trường

- Windows PowerShell.
- Node.js `20.19+` hoặc `22.12+` (phiên bản mới hơn cũng dùng được).
- Để xem dữ liệu và thao tác duyệt thật: .NET 10 SDK, Docker Desktop và PostgreSQL qua Docker Compose.

Chỉ cần Node.js để mở các trang giao diện. Không có backend, ứng dụng có thể vào chế độ demo cục bộ, nhưng inbox và chi tiết duyệt không có dữ liệu API.

## 3. Khởi chạy backend để dùng đầy đủ

Tại thư mục gốc repository, mở một terminal PowerShell:

```powershell
docker compose up -d postgres rabbitmq pgadmin
dotnet restore QtkdSolution.sln
dotnet run --project src/Api/Qtkd.Api.csproj --launch-profile http
```

API chạy tại `http://localhost:5210`; Swagger tại `http://localhost:5210/swagger`. Launch profile `http` dùng môi trường Development; cấu hình Development tự migrate và seed dữ liệu khi khởi động theo cấu hình hiện tại.

Tài khoản mẫu được mô tả trong [Task 42 — Seed quy trình mặc định](./task42.md). Các tài khoản mẫu dùng mật khẩu `Password123!`, ví dụ:

| Tài khoản | Vai trò / mục đích |
|---|---|
| `tp_kinhdoanh` | Manager Kinh doanh |
| `tp_kinhdoanh_2` | Manager Kinh doanh thứ hai |
| `tp_phapche` | Manager Pháp chế |
| `giamdoc` | Ban Giám đốc |
| `nv_kinhdoanh` | Nhân viên Kinh doanh |

Inbox chỉ trả các bước đang `Pending` được giao đích danh cho user đang đăng nhập. ADMIN cũng chỉ xem công việc được giao cho chính tài khoản ADMIN; không có quyền xem inbox thay người khác.

## 4. Khởi chạy frontend

Mở **terminal PowerShell thứ hai** tại thư mục repository:

```powershell
Set-Location .\src\Web
npm ci
npm run dev
```

Mở `http://localhost:5173`, đăng nhập bằng một tài khoản mẫu ở trên rồi chọn **Phê duyệt**. Nếu API chạy ở URL khác `http://localhost:5210`, đặt biến môi trường trước khi chạy Vite:

```powershell
$env:VITE_API_BASE_URL = "http://localhost:5210"
npm run dev
```

Muốn dừng frontend hoặc backend, nhấn `Ctrl+C` trong terminal tương ứng. Dừng các dịch vụ Docker bằng:

```powershell
docker compose down
```

## 5. Luồng kiểm tra giao diện

1. Đăng nhập bằng một tài khoản có bước duyệt được giao. Dữ liệu seed chỉ tạo quy trình và user mẫu; cần có một hồ sơ đã gửi duyệt để inbox có dòng.
2. Mở **Phê duyệt**:
   - Chọn loại hồ sơ để lọc.
   - Danh sách hỗ trợ phân trang, tối đa 20 dòng mỗi trang.
   - Chọn một dòng để mở hồ sơ.
3. Trong trang duyệt:
   - Kiểm tra dữ liệu hợp đồng/phụ lục và timeline.
   - **Duyệt** gửi quyết định ngay.
   - **Yêu cầu chỉnh sửa** mở hộp nhập lý do bắt buộc.
   - **Từ chối** hỏi xác nhận trước, sau đó yêu cầu lý do bắt buộc.
4. Sau quyết định thành công, trang hiển thị thông báo, tải lại tiến độ và cập nhật số lượng inbox.
5. Để kiểm tra `403`/`409`, mở lại hồ sơ đã xử lý hoặc đăng nhập user không phải người được giao rồi thử quyết định. Backend vẫn là nơi kiểm tra quyền cuối cùng.

## 6. Giới hạn tích hợp hiện tại

- API inbox chỉ trả bước `Pending`; bộ lọc trạng thái không thể hiển thị các hồ sơ đã duyệt/từ chối vì chúng không nằm trong inbox.
- Trang chi tiết hiện hỗ trợ hồ sơ `Contract` và `Addendum`. API TASK-53 chưa hỗ trợ quyết định cho `PriceList`/`PaymentStatement`; backend trả `422` cho các loại này.
- API danh sách tệp hiện giới hạn quyền xem cho chủ hồ sơ; người duyệt khác chủ hồ sơ có thể nhận `403`. Backend hiện chưa có endpoint tải nội dung tệp, vì vậy giao diện chỉ hiển thị metadata nếu API trả danh sách thành công.
- Nếu trình duyệt báo lỗi kết nối API, kiểm tra backend tại `http://localhost:5210/swagger`. Trạng thái đó khác với inbox rỗng; giao diện sẽ hiện lỗi tải thay vì báo không có hồ sơ.

## 7. Build và test frontend

Build kiểm tra TypeScript và tạo bản production:

```powershell
Set-Location .\src\Web
npm run build
```

`package.json` hiện khai báo script `npm test` nhưng chưa khai báo/cài dependency `vitest`; vì vậy lệnh test chưa chạy được sau `npm ci`. Không xem việc `npm test` thất bại do thiếu Vitest là kết quả test thành công.
