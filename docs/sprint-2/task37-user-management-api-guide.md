# Tài liệu API Quản trị Người dùng & Phân quyền (TASK-37)

Tài liệu đặc tả các API quản trị người dùng thuộc **Sprint 02 - Phân hệ Identity** để đội ngũ Frontend nắm rõ cấu trúc dữ liệu, quy tắc kiểm tra và hành vi của hệ thống khi tích hợp.

---

## 1. Thông tin chung & Quyền truy cập

- **Base URL**: `/api/v1/identity/users`
- **Xác thực**: Yêu cầu JWT Access Token trong Header:
  ```http
  Authorization: Bearer <access_token>
  ```
- **Phân quyền**:
  - **Các API thay đổi dữ liệu** (`POST`, `PUT`, `DELETE`): Chỉ người dùng có quyền `users.manage` (hoặc `user.manage`) hoặc vai trò `ADMIN` mới được phép gọi. Người dùng khác sẽ nhận mã lỗi **`403 Forbidden`**.
  - **Các API xem danh sách / chi tiết** (`GET`): Cho phép người dùng có quyền `users.manage`, `user.manage`, `users.view`, hoặc vai trò `ADMIN`, `MANAGER`, `DIRECTOR`. Các vai trò khác (như `STAFF`) nhận **`403 Forbidden`**.

---

## 2. Hành vi & Ràng buộc nghiệp vụ đã triển khai

1. **Băm mật khẩu tạm**: Mật khẩu tạm khi tạo tài khoản được băm bằng thuật toán **BCrypt (Work factor = 11)** giống với cơ chế đăng nhập hiện tại. Nếu bỏ trống `temporaryPassword`, hệ thống tự động sử dụng mật khẩu tạm mặc định là `Password123!`.
2. **Kiểm tra trùng lặp**: `username` và `email` là duy nhất (không phân biệt hoa thường). Nếu trùng sẽ trả về **`409 Conflict`**.
3. **Không cho phép tự khóa chính mình**: Nếu tài khoản đang đăng nhập gọi API khóa chính tài khoản của mình (`isActive: false` với `id` trùng với người gọi), API sẽ từ chối và trả về **`409 Conflict`**.
4. **Thu hồi phiên đăng nhập khi khóa tài khoản**: Khi chuyển `isActive` sang `false`, hệ thống tự động thu hồi (revoke) toàn bộ Refresh Token còn hiệu lực của người dùng đó.
5. **Ràng buộc vai trò**:
   - Mỗi người dùng phải có ít nhất 1 vai trò (nếu gỡ vai trò cuối cùng sẽ trả về **`400 Bad Request`**).
   - Không cho phép tài khoản `ADMIN` tự gỡ vai trò `ADMIN` của chính mình nếu là Admin đang hoạt động duy nhất trong hệ thống (**`409 Conflict`**).

---

## 3. Cấu trúc Dữ liệu (TypeScript Types)

```typescript
export interface DepartmentDto {
  id: string;
  code: string;
  name: string;
}

export interface UserDto {
  id: string;
  username: string;
  fullName: string;
  email: string;
  phone?: string | null;
  isActive: boolean;
  department?: DepartmentDto | null;
  roles: string[];
  permissions: string[];
  createdAt: string;
  lastLoginAt?: string | null;
}

export interface CreateUserRequest {
  username: string;           // Bắt buộc, 3-50 ký tự, chỉ gồm chữ, số, '_', '.'
  fullName: string;           // Bắt buộc, tối đa 150 ký tự
  email: string;              // Bắt buộc, đúng định dạng email, tối đa 150 ký tự
  phone?: string;             // Tùy chọn, đúng định dạng SĐT, tối đa 20 ký tự
  temporaryPassword?: string; // Tùy chọn, tối thiểu 6 ký tự (mặc định: 'Password123!')
  departmentId: string;       // Bắt buộc, UUID phòng ban đang hoạt động
  roleCodes?: string[];       // Tùy chọn (mặc định: ['STAFF'])
}

export interface UpdateUserStatusRequest {
  isActive: boolean;          // Bắt buộc (true: mở khóa, false: khóa)
  reason?: string;            // Tùy chọn, tối đa 500 ký tự
}

export interface ChangeDepartmentRequest {
  departmentId: string;       // Bắt buộc, UUID phòng ban mới đang hoạt động
}

export interface UpdateUserRolesRequest {
  roleCodes: string[];        // Bắt buộc, ít nhất 1 mã vai trò hợp lệ
}

export interface AssignRoleRequest {
  roleCode: string;           // Bắt buộc
}

export interface UserFilterQuery {
  searchTerm?: string;        // Tìm gần đúng theo họ tên, username, email hoặc SĐT
  departmentId?: string;      // Lọc theo UUID phòng ban
  isActive?: boolean;         // Lọc theo trạng thái (true / false)
  roleCode?: string;          // Lọc theo mã vai trò
}
```

---

## 4. Chi tiết các Endpoints

### 4.1. Lấy danh sách người dùng
- **Method & URL**: `GET /api/v1/identity/users`
- **Query Params** (`UserFilterQuery`): `searchTerm`, `departmentId`, `isActive`, `roleCode` (tất cả đều tùy chọn).
- **Response `200 OK`**: Mảng `UserDto[]`, sắp xếp theo `fullName` rồi đến `username`.

### 4.2. Lấy chi tiết một người dùng
- **Method & URL**: `GET /api/v1/identity/users/{id}`
- **Response `200 OK`**: Đối tượng `UserDto`.
- **Response `404 Not Found`**: Không tìm thấy người dùng với `id` đã truyền.

### 4.3. Tạo mới người dùng
- **Method & URL**: `POST /api/v1/identity/users`
- **Request Body** (`CreateUserRequest`):
  ```json
  {
    "username": "nguyen.van.a",
    "fullName": "Nguyễn Văn A",
    "email": "a.nguyen@qtkd.local",
    "phone": "0987654321",
    "temporaryPassword": "Password123!",
    "departmentId": "11111111-1111-1111-1111-111111111111",
    "roleCodes": ["STAFF"]
  }
  ```
- **Response `201 Created`**: Đối tượng `UserDto` vừa tạo kèm header `Location`.
- **Lỗi có thể trả về**:
  - `400 Bad Request`: Dữ liệu đầu vào không hợp lệ, phòng ban đang ngưng hoạt động, hoặc mã vai trò không tồn tại.
  - `404 Not Found`: `departmentId` không tồn tại.
  - `409 Conflict`: `username` hoặc `email` đã tồn tại.

### 4.4. Khóa / Mở khóa tài khoản
- **Method & URL**: `PUT /api/v1/identity/users/{id}/status`
- **Request Body** (`UpdateUserStatusRequest`):
  ```json
  {
    "isActive": false,
    "reason": "Tạm khóa tài khoản"
  }
  ```
- **Response `200 OK`**: Đối tượng `UserDto` sau khi cập nhật.
- **Lỗi có thể trả về**:
  - `404 Not Found`: Không tìm thấy người dùng.
  - `409 Conflict`: Tự khóa chính tài khoản đang đăng nhập (`"Không thể tự khóa tài khoản của chính mình. Vui lòng liên hệ một quản trị viên khác."`).

### 4.5. Đổi phòng ban
- **Method & URL**: `PUT /api/v1/identity/users/{id}/department`
- **Request Body** (`ChangeDepartmentRequest`):
  ```json
  {
    "departmentId": "22222222-2222-2222-2222-222222222222"
  }
  ```
- **Response `200 OK`**: Đối tượng `UserDto` sau khi cập nhật phòng ban.
- **Lỗi có thể trả về**:
  - `400 Bad Request`: Phòng ban mới đang ngưng hoạt động.
  - `404 Not Found`: Không tìm thấy người dùng hoặc phòng ban.

### 4.6. Cập nhật / Đồng bộ toàn bộ vai trò
- **Method & URL**: `PUT /api/v1/identity/users/{id}/roles`
- **Request Body** (`UpdateUserRolesRequest`):
  ```json
  {
    "roleCodes": ["MANAGER", "STAFF"]
  }
  ```
- **Response `200 OK`**: Đối tượng `UserDto` với danh sách `roles` và `permissions` mới.
- **Lỗi có thể trả về**:
  - `400 Bad Request`: Danh sách `roleCodes` rỗng hoặc chứa mã vai trò không tồn tại.
  - `404 Not Found`: Không tìm thấy người dùng.
  - `409 Conflict`: Tự gỡ vai trò `ADMIN` khi là quản trị viên đang hoạt động duy nhất.

### 4.7. Gán thêm một vai trò
- **Method & URL**: `POST /api/v1/identity/users/{id}/roles`
- **Request Body** (`AssignRoleRequest`):
  ```json
  {
    "roleCode": "MANAGER"
  }
  ```
- **Response `200 OK`**: Đối tượng `UserDto` sau khi gán vai trò (nếu người dùng đã có vai trò này sẵn thì vẫn trả về `200 OK`).
- **Lỗi có thể trả về**:
  - `400 Bad Request`: `roleCode` bị trống.
  - `404 Not Found`: Không tìm thấy người dùng hoặc vai trò.

### 4.8. Gỡ bỏ một vai trò
- **Method & URL**: `DELETE /api/v1/identity/users/{id}/roles/{roleCode}`
- **Response `200 OK`**: Đối tượng `UserDto` sau khi gỡ vai trò.
- **Lỗi có thể trả về**:
  - `400 Bad Request`: Cố gắng gỡ vai trò cuối cùng của người dùng.
  - `404 Not Found`: Không tìm thấy người dùng.
  - `409 Conflict`: Tự gỡ vai trò `ADMIN` khi là quản trị viên đang hoạt động duy nhất.

---

## 5. Định dạng Phản hồi Lỗi

API trả về lỗi theo chuẩn **RFC 7807 (`ProblemDetails`)**:

```json
{
  "type": "https://httpstatuses.com/409",
  "title": "Dữ liệu xung đột hoặc vi phạm ràng buộc kinh doanh.",
  "status": 409,
  "detail": "Không thể tự khóa tài khoản của chính mình. Vui lòng liên hệ một quản trị viên khác."
}
```

| Mã HTTP | Ý nghĩa |
|---|---|
| `200` / `201` | Thành công |
| `400` | Dữ liệu đầu vào hoặc tham số không hợp lệ (kèm `errors` khi lỗi validation) |
| `401` | Chưa xác thực hoặc JWT Token không hợp lệ / hết hạn |
| `403` | Không có quyền thực hiện thao tác |
| `404` | Không tìm thấy tài nguyên (người dùng, phòng ban hoặc vai trò) |
| `409` | Xung đột dữ liệu hoặc vi phạm ràng buộc nghiệp vụ |
