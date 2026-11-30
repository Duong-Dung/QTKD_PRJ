# Hướng dẫn Tích hợp API Quản trị Người dùng & Phân quyền (TASK-37)

Tài liệu kỹ thuật chi tiết dành cho đội ngũ phát triển Giao diện (Frontend) và Tích hợp hệ thống thuộc **Sprint 02 - Dự án QTKD Logistics (Phân hệ Identity & Access Management)**.

---

## 1. Tổng quan & Cơ chế Phân quyền (Authorization)

- **Mục tiêu**: Cung cấp các API quản lý vòng đời tài khoản người dùng (tạo mới, khóa/mở khóa, điều chuyển phòng ban, gán và gỡ bỏ vai trò người dùng).
- **Base URL**: `http://localhost:5210/api/v1/identity/users`
- **Xác thực (Authentication)**: Bắt buộc đính kèm JWT Access Token vào Header:
  ```http
  Authorization: Bearer <access_token>
  ```
- **Quy tắc phân quyền (Security Guards)**:
  1. Chỉ người dùng sở hữu quyền `users.manage` (hoặc `user.manage` hoặc vai trò `ADMIN`) mới có quyền thực hiện các thao tác quản trị. Nếu tài khoản không có quyền, API trả về mã lỗi **`403 Forbidden`**.
  2. **Bảo vệ tài khoản cá nhân (Self-lock prevention)**: Người dùng **không được phép tự khóa tài khoản của chính mình**. Nếu cố tình khóa, API lập tức phản hồi **`409 Conflict`**.
  3. **Bảo vệ vai trò Quản trị viên tối cao**: Không cho phép gỡ vai trò `ADMIN` của tài khoản Admin nếu đó là Admin duy nhất đang hoạt động trong hệ thống (**`409 Conflict`**).
  4. **Thu hồi phiên đăng nhập**: Khi một tài khoản bị khóa (`isActive = false`), hệ thống sẽ **thu hồi (revoke) toàn bộ Refresh Token** của tài khoản đó, buộc người dùng bị khóa phải đăng xuất ngay lập tức.
  5. **Bảo mật mật khẩu tạm**: Mật khẩu tạm được băm tự động theo thuật toán **BCrypt (Work factor = 11)**, hoàn toàn tương thích và đồng bộ với cơ chế đăng nhập của hệ thống.

---

## 2. Mô hình Dữ liệu (TypeScript Types for Frontend)

```typescript
// Mô hình phòng ban
export interface DepartmentDto {
  id: string;             // UUID phòng ban
  code: string;           // Mã phòng ban (SALES, IT, WAREHOUSE, ACC...)
  name: string;           // Tên phòng ban
}

// Mô hình thông tin người dùng hoàn chỉnh
export interface UserDto {
  id: string;             // UUID người dùng
  username: string;       // Tên đăng nhập
  fullName: string;       // Họ và tên
  email: string;          // Địa chỉ email
  phone?: string | null;  // Số điện thoại liên hệ
  isActive: boolean;      // true: Hoạt động | false: Bị khóa
  department?: DepartmentDto | null; // Phòng ban trực thuộc
  roles: string[];        // Danh sách mã vai trò (ADMIN, SALES_STAFF, MANAGER...)
  permissions: string[];  // Danh sách quyền hạn hiệu lực
  createdAt: string;      // Thời điểm tạo tài khoản (ISO 8601)
  lastLoginAt?: string | null; // Thời điểm đăng nhập gần nhất
}

// Request: Tạo mới người dùng
export interface CreateUserRequest {
  username: string;          // Bắt buộc (3 - 50 ký tự, chỉ chữ cái, số, _, .)
  fullName: string;          // Bắt buộc (tối đa 150 ký tự)
  email: string;             // Bắt buộc (chuẩn email RFC)
  phone?: string;            // Tùy chọn (tối đa 20 ký tự)
  temporaryPassword?: string;// Tùy chọn (tối thiểu 6 ký tự, mặc định: 'Password123!')
  departmentId: string;      // Bắt buộc (UUID phòng ban hợp lệ)
  roleCodes?: string[];      // Tùy chọn (mặc định: ['STAFF'])
}

// Request: Cập nhật trạng thái khóa / mở khóa
export interface UpdateUserStatusRequest {
  isActive: boolean;         // true: Mở khóa | false: Khóa tài khoản
  reason?: string;           // Lý do khóa/mở khóa (phục vụ Audit Log)
}

// Request: Điều chuyển phòng ban
export interface ChangeDepartmentRequest {
  departmentId: string;      // UUID phòng ban mới
}

// Request: Cập nhật toàn bộ vai trò
export interface UpdateUserRolesRequest {
  roleCodes: string[];       // Danh sách các vai trò mới cần gán
}

// Request: Gán một vai trò
export interface AssignRoleRequest {
  roleCode: string;          // Ví dụ: 'ADMIN', 'SALES_STAFF', 'MANAGER'
}

// Query parameters cho bộ lọc tìm kiếm
export interface UserFilterQuery {
  searchTerm?: string;       // Tìm theo tên đăng nhập, họ tên, email, sđt
  departmentId?: string;     // Lọc theo phòng ban
  isActive?: boolean;        // Lọc theo trạng thái hoạt động (true/false)
  roleCode?: string;         // Lọc theo vai trò (ví dụ: 'SALES_STAFF')
}
```

---

## 3. Danh sách Chi tiết các API Endpoints

### 3.1. Lấy danh sách người dùng (Hỗ trợ Tìm kiếm & Lọc)
- **Endpoint**: `GET /api/v1/identity/users`
- **Query Params**:
  - `searchTerm`: (string) từ khóa tìm kiếm
  - `departmentId`: (UUID) lọc theo phòng ban
  - `isActive`: (boolean) `true` (đang hoạt động) hoặc `false` (đã khóa)
  - `roleCode`: (string) lọc theo mã vai trò
- **Header**: `Authorization: Bearer <token>`
- **Response `200 OK`**:
```json
[
  {
    "id": "23a1e944-14b5-4b5c-a570-fc53966bca50",
    "username": "admin",
    "fullName": "Quản Trị Viên Hệ Thống",
    "email": "admin@qtkd.local",
    "phone": "0901234567",
    "isActive": true,
    "department": {
      "id": "11111111-1111-1111-1111-111111111111",
      "code": "IT",
      "name": "Phòng Công nghệ thông tin"
    },
    "roles": ["ADMIN"],
    "permissions": ["users.manage", "contracts.approve", "customers.manage"],
    "createdAt": "2026-11-01T08:00:00Z",
    "lastLoginAt": "2026-11-30T09:15:00Z"
  }
]
```

---

### 3.2. Xem thông tin chi tiết một người dùng
- **Endpoint**: `GET /api/v1/identity/users/{id}`
- **Response `200 OK`**: Trả về `UserDto` của người dùng.
- **Response `404 Not Found`**: Nếu không tìm thấy người dùng theo UUID cung cấp.

---

### 3.3. Tạo mới tài khoản người dùng (Create User)
- **Endpoint**: `POST /api/v1/identity/users`
- **Request Body**:
```json
{
  "username": "nguyen.van.a",
  "fullName": "Nguyễn Văn A",
  "email": "a.nguyen@qtkd.local",
  "phone": "0987654321",
  "temporaryPassword": "Password123!",
  "departmentId": "11111111-1111-1111-1111-111111111111",
  "roleCodes": ["SALES_STAFF"]
}
```
> **Lưu ý**: Nếu `temporaryPassword` để trống, hệ thống tự động gán mật khẩu tạm mặc định là `Password123!`.
- **Response `201 Created`**: Trả về `UserDto` của tài khoản vừa tạo kèm Header `Location: /api/v1/identity/users/{id}`.
- **Lỗi thường gặp**:
  - `400 Bad Request`: Thiếu trường bắt buộc, định dạng email sai, hoặc độ dài mật khẩu quá ngắn.
  - `409 Conflict`: Tên đăng nhập hoặc Email đã tồn tại trong hệ thống.

---

### 3.4. Khóa hoặc Mở khóa tài khoản (Lock / Unlock)
- **Endpoint**: `PATCH /api/v1/identity/users/{id}/status`
- **Request Body**:
```json
{
  "isActive": false,
  "reason": "Tạm dừng hoạt động theo quyết định kỷ luật nội bộ"
}
```
- **Response `200 OK`**: Trả về `UserDto` đã cập nhật trạng thái mới.
- **Ràng buộc an toàn quan trọng**:
  - Không thể tự khóa tài khoản đang đăng nhập. Nếu gọi với `id` của chính mình và `isActive: false`, API trả về:
  ```json
  {
    "type": "https://httpstatuses.com/409",
    "title": "Dữ liệu xung đột hoặc vi phạm ràng buộc kinh doanh.",
    "status": 409,
    "detail": "Không thể tự khóa tài khoản của chính mình. Vui lòng liên hệ một quản trị viên khác."
  }
  ```

---

### 3.5. Điều chuyển phòng ban (Change Department)
- **Endpoint**: `PATCH /api/v1/identity/users/{id}/department`
- **Request Body**:
```json
{
  "departmentId": "22222222-2222-2222-2222-222222222222"
}
```
- **Response `200 OK`**: Trả về `UserDto` với phòng ban mới.
- **Response `404 Not Found`**: Nếu phòng ban không tồn tại hoặc đã bị ngừng hoạt động.

---

### 3.6. Cập nhật toàn bộ vai trò (Sync Roles)
- **Endpoint**: `PUT /api/v1/identity/users/{id}/roles`
- **Request Body**:
```json
{
  "roleCodes": ["SALES_MANAGER", "SALES_STAFF"]
}
```
- **Response `200 OK`**: Trả về `UserDto` với danh sách vai trò cập nhật.
- **Response `409 Conflict`**: Nếu cố tình loại bỏ vai trò `ADMIN` của Quản trị viên duy nhất.

---

### 3.7. Gán thêm một vai trò (Assign Single Role)
- **Endpoint**: `POST /api/v1/identity/users/{id}/roles`
- **Request Body**:
```json
{
  "roleCode": "MANAGER"
}
```
- **Response `200 OK`**: Trả về `UserDto`.

---

### 3.8. Gỡ bỏ một vai trò (Remove Single Role)
- **Endpoint**: `DELETE /api/v1/identity/users/{id}/roles/{roleCode}`
- **Ví dụ**: `DELETE /api/v1/identity/users/23a1e944-14b5-4b5c-a570-fc53966bca50/roles/SALES_STAFF`
- **Response `200 OK`**: Trả về `UserDto` sau khi gỡ vai trò.

---

## 4. Bảng mã lỗi HTTP & Định dạng Phản hồi Lỗi Chuẩn

Tất cả các API tuân thủ định dạng chuẩn **RFC 7807 (Problem Details)**:
```json
{
  "type": "https://httpstatuses.com/400",
  "title": "Dữ liệu yêu cầu không hợp lệ.",
  "status": 400,
  "detail": "Định dạng email không hợp lệ.",
  "errors": {
    "Email": ["Định dạng email không hợp lệ."]
  }
}
```

| Mã HTTP | Ý nghĩa | Xử lý giao diện (Frontend UX) |
|---|---|---|
| **200 OK** / **201 Created** | Thành công | Hiển thị Toast thông báo thành công, làm mới bảng dữ liệu |
| **400 Bad Request** | Lỗi validate dữ liệu đầu vào | Hiển thị lỗi đỏ dưới từng ô nhập liệu trong form |
| **401 Unauthorized** | Chưa đăng nhập hoặc Token hết hạn | Chuyển hướng người dùng về trang `/login` |
| **403 Forbidden** | Không có quyền `users.manage` | Hiển thị thông báo "Bạn không có quyền thực hiện thao tác này" |
| **404 Not Found** | Không tìm thấy người dùng / phòng ban | Thông báo dữ liệu không tồn tại hoặc đã bị xóa |
| **409 Conflict** | Trùng lặp username/email, hoặc tự khóa chính mình | Hiển thị Alert/Modal cảnh báo chi tiết theo trường `detail` |

---

## 5. Khuyến nghị Thiết kế Giao diện (UX/UI Recommendations)

1. **Vô hiệu hóa hoặc ẩn thao tác tự khóa chính mình**:
   - Khi render danh sách người dùng, hãy so sánh `user.id` với `currentUser.id` lấy từ State / Token.
   - Nếu `user.id === currentUser.id`, hãy **disable** công tắc Khóa tài khoản hoặc hiển thị tooltip giải thích: *"Không thể tự khóa tài khoản của chính bạn"*.
2. **Xác nhận kép (Confirmation Modal)**:
   - Với thao tác Khóa tài khoản hoặc Đổi vai trò Admin, nên có hộp thoại Modal yêu cầu xác nhận trước khi gửi API.
3. **Mật khẩu tạm**:
   - Khi tạo tài khoản thành công, hiển thị Modal hoặc Dialog cho phép Quản trị viên sao chép thông tin tài khoản và mật khẩu tạm để gửi cho nhân viên.

---

## 6. Hướng dẫn Khởi chạy Backend API (Khắc phục lỗi không kết nối được Port 5210)

Khi Frontend hiển thị thông báo:
> *"Không thể tải dữ liệu khách hàng. Không thể kết nối đến máy chủ Backend API (http://localhost:5210). Vui lòng kiểm tra dịch vụ API đang chạy."*

Nguyên nhân do tiến trình Backend .NET API chưa được bật trên máy. Bạn thực hiện các bước sau để khởi chạy:

### Cách 1: Khởi chạy trực tiếp từ Terminal / PowerShell
```powershell
cd D:\QTKD_Project\src\Api
dotnet run --launch-profile "http"
```
*API sẽ lắng nghe tại `http://localhost:5210` và Swagger UI tại `http://localhost:5210/swagger`.*

### Cách 2: Khởi chạy bằng Docker Compose (Nếu dùng Docker)
```powershell
cd D:\QTKD_Project
docker compose up -d
```
