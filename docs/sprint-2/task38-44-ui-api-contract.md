# API contract cho giao diện Task 38 và Task 44

Tài liệu này mô tả các request/response mà giao diện hiện gọi để triển khai màn hình **Quản lý người dùng** và **Cấu hình quy trình**.

## Trạng thái API trong repository

| API | Trạng thái |
|---|---|
| `GET /api/v1/identity/users`, `GET /api/v1/identity/roles` | Đã có |
| `POST /api/v1/identity/users`, `PUT .../{id}/status`, `PUT .../{id}/department`, `PUT .../{id}/roles` | Đã có |
| `PUT /api/v1/identity/users/{id}` để sửa hồ sơ | **Chưa có** |
| API danh mục phòng ban | **Chưa có**; giao diện hiện suy ra phòng ban từ danh sách user |
| API cấu hình workflow và đếm người phù hợp | **Chưa có**; `WorkflowController` hiện chỉ có `/info` |

Các endpoint được đánh dấu **Chưa có** là hợp đồng mà frontend hiện dự kiến gọi, cần được triển khai ở backend. Frontend chỉ hiển thị lỗi API nếu server chưa hỗ trợ endpoint; không giả lập lưu thành công.

## Quy ước chung

- Base path: `/api/v1`; request cần `Authorization: Bearer <access_token>`.
- JSON dùng camelCase. ID là UUID dạng chuỗi.
- Lỗi nên theo RFC 7807 `ProblemDetails`. Frontend hiển thị `detail`; nếu có `errors`, hiển thị các nội dung validation.
- `UserDto` giao diện sử dụng:

```json
{
  "id": "uuid",
  "username": "nguyen.van.a",
  "fullName": "Nguyễn Văn A",
  "email": "a.nguyen@example.local",
  "phone": null,
  "isActive": true,
  "department": { "id": "uuid", "code": "KD", "name": "Kinh doanh" },
  "roles": ["STAFF"],
  "permissions": ["contracts.view"],
  "createdAt": "2026-12-03T06:00:00Z",
  "lastLoginAt": null
}
```

`department` có thể là `null`; `phone` và `lastLoginAt` có thể là `null`.

## Task 38 — Quản lý người dùng

### Đọc danh sách và danh mục vai trò

#### `GET /api/v1/identity/users`

Trả về `UserDto[]`. Giao diện hiện tải toàn bộ danh sách rồi lọc phía client theo họ tên/tên đăng nhập, phòng ban và `isActive`. API hiện có cũng nhận query `searchTerm`, `departmentId`, `isActive`, `roleCode`; có thể hỗ trợ lọc phía server sau này nhưng không bắt buộc cho giao diện hiện tại.

#### `GET /api/v1/identity/roles`

Trả về `RoleDto[]`:

```json
[
  {
    "id": "uuid",
    "code": "STAFF",
    "name": "Chuyên viên",
    "permissions": ["contracts.view"]
  }
]
```

API này đã có trong `AuthController`.

### Tạo người dùng

#### `POST /api/v1/identity/users` — đã có

Request:

```json
{
  "username": "nguyen.van.a",
  "fullName": "Nguyễn Văn A",
  "email": "a.nguyen@example.local",
  "phone": "0900000000",
  "temporaryPassword": "Password123!",
  "departmentId": "uuid",
  "roleCodes": ["STAFF"]
}
```

`phone` và `temporaryPassword` có thể bỏ qua; password mặc định theo quy tắc hiện tại của API. `roleCodes` phải có ít nhất một vai trò nếu client gửi lên. Trả `201 Created` và user vừa tạo.

### Sửa người dùng

#### `PUT /api/v1/identity/users/{id}` — cần bổ sung

Giao diện gọi endpoint này khi họ tên, email hoặc số điện thoại thay đổi:

```json
{
  "fullName": "Nguyễn Văn A",
  "email": "a.nguyen@example.local",
  "phone": "0900000000"
}
```

Trả `200 OK` và `UserDto` sau cập nhật. Nên dùng cùng quy tắc uniqueness email không phân biệt hoa thường; trả `400` khi validation sai, `404` khi không có user và `409` khi email bị trùng. Username không sửa được trên giao diện.

Thay đổi phòng ban và vai trò được gửi riêng qua các endpoint đã có:

- `PUT /api/v1/identity/users/{id}/department`, body `{"departmentId":"uuid"}`.
- `PUT /api/v1/identity/users/{id}/roles`, body `{"roleCodes":["MANAGER","STAFF"]}`.

Cả hai trả `200 OK` và `UserDto`. Vai trò không được để danh sách rỗng.

### Khóa / mở khóa

#### `PUT /api/v1/identity/users/{id}/status` — đã có

Request khóa:

```json
{ "isActive": false, "reason": "Tạm khóa tài khoản" }
```

Request mở khóa:

```json
{ "isActive": true }
```

Trả `200 OK` và `UserDto`. Khi khóa, API hiện thu hồi refresh token và không cho phép user tự khóa tài khoản của mình (`409 Conflict`).

### Phòng ban

Hiện giao diện lấy danh sách phòng ban từ `department` của các user đã tải. Vì vậy phòng ban chưa có nhân sự sẽ không xuất hiện trong bộ lọc/form tạo hoặc sửa.

Để danh mục đầy đủ, đề xuất bổ sung:

#### `GET /api/v1/identity/departments?isActive=true` — chưa có, chưa được frontend gọi

Trả `DepartmentDto[]`:

```json
[
  { "id": "uuid", "code": "KD", "name": "Kinh doanh" }
]
```

Chỉ trả phòng ban đang hoạt động khi `isActive=true`; sau khi endpoint có mặt cần cập nhật frontend dùng danh mục này thay cho việc suy ra từ users.

### Quyền truy cập

- Menu Người dùng chỉ hiển thị cho role `ADMIN` ở frontend.
- API vẫn phải kiểm tra quyền server-side: xem danh sách theo quy tắc hiện hành; tạo/sửa/khóa cần `users.manage` hoặc `user.manage`, hoặc role `ADMIN`.

## Task 44 — Cấu hình quy trình

### Kiểu dữ liệu

Các enum dùng đúng tên trong backend:

- `entityType`: `Contract`, `Addendum`, `PriceList`, `PaymentStatement`.
- `assigneeType`: `User`, `RoleInDepartment`.
- `onReject`: `Rejected`, `RevisionRequested`.

Workflow definition mà frontend gửi/nhận:

```json
{
  "id": "uuid",
  "code": "CONTRACT_APPROVAL",
  "entityType": "Contract",
  "name": "Duyệt hợp đồng",
  "version": 1,
  "isActive": true,
  "steps": [
    {
      "id": "uuid",
      "stepOrder": 1,
      "name": "Quản lý Kinh doanh",
      "assigneeType": "RoleInDepartment",
      "assigneeUserId": null,
      "assigneeRoleId": "uuid",
      "assigneeDepartmentId": "uuid",
      "onReject": "RevisionRequested"
    }
  ]
}
```

`id` của definition không có khi tạo mới; `id` của step có thể không có khi thêm bước. Khi `assigneeType=User`, cần `assigneeUserId` và để `assigneeRoleId`, `assigneeDepartmentId` là `null`. Khi `assigneeType=RoleInDepartment`, cần `assigneeRoleId` và `assigneeDepartmentId`, `assigneeUserId` là `null`.

### Danh sách

#### `GET /api/v1/workflow/definitions` — cần bổ sung

Trả về `WorkflowDefinitionDto[]`, kèm `steps` đầy đủ. Giao diện lọc theo loại hồ sơ phía client và hiển thị nhãn `Đang áp dụng` khi `isActive=true`.

### Tạo và cập nhật

#### `POST /api/v1/workflow/definitions` — cần bổ sung

Nhận workflow definition không có `id`; trả `201 Created` và definition mới.

#### `PUT /api/v1/workflow/definitions/{id}` — cần bổ sung

Nhận toàn bộ definition và danh sách `steps`. Giao diện gửi lại toàn bộ danh sách bước đã sắp thứ tự; backend cần hiểu danh sách này là cấu hình hoàn chỉnh: cập nhật bước hiện có, tạo bước mới và xóa bước đã bị loại khỏi danh sách. Nên xử lý cập nhật thứ tự trong transaction để tránh va chạm unique `(definition_id, step_order)`.

Validation tối thiểu:

- `code`, `name` không rỗng; `version >= 1`.
- Có ít nhất một step; mỗi step có `name` và `stepOrder` liên tiếp từ `1`.
- Người xử lý đúng theo `assigneeType` như mô tả trên.
- Không có hơn một definition `isActive=true` cho cùng `entityType`. Trả `409 Conflict` nếu vi phạm hoặc nếu unique index chặn kích hoạt trùng.
- Kiểm tra đối tượng role, department, user tồn tại và còn hoạt động.

Trả `200 OK` và definition đầy đủ sau cập nhật. Với lỗi validation, trả `400` kèm `errors` hoặc `detail`; form hiển thị nguyên nhân ngay tại form.

### Đếm người phù hợp

#### `GET /api/v1/workflow/count-assignees` — cần bổ sung

Giao diện gọi lại sau khi thay đổi người xử lý; có debounce ngắn. Các query hiện được gửi:

- Người cụ thể: `?assigneeType=User&userId={userId}`
- Vai trò + phòng ban: `?assigneeType=RoleInDepartment&roleId={roleId}&departmentId={departmentId}`

Response được frontend chấp nhận theo một trong hai dạng:

```json
2
```

hoặc:

```json
{ "count": 2 }
```

Đếm user đang hoạt động phù hợp với tiêu chí. Với người cụ thể, trả `1` nếu user tồn tại/đang hoạt động, nếu không thì `0`. Với vai trò + phòng ban, đếm user hoạt động có cả vai trò và phòng ban tương ứng. Khi `count=0`, giao diện cảnh báo và chặn lưu quy trình. Lỗi API được hiển thị tại bước tương ứng.

### Quyền truy cập

- Menu cấu hình quy trình chỉ hiển thị cho role `ADMIN`.
- Các endpoint đọc/ghi phải kiểm tra quyền ở backend; đề xuất yêu cầu `workflow.configure` hoặc role `ADMIN` cho thao tác thay đổi.
- Không dựa vào việc ẩn menu để bảo vệ API.
