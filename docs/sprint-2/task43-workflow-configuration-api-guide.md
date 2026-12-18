# Hướng dẫn API Cấu hình Quy trình Phê duyệt (TASK-43)

> **Dự án:** QTKD ABC Logistics  
> **Sprint:** 02 · **PBI:** PB-13 · **Phụ trách:** Huy  
> **Cập nhật:** 03/12/2026  
> **Đối tượng sử dụng:** Thành viên làm TASK-44 và các phần Workflow tiếp theo.

Tài liệu bàn giao theo source hiện tại, sau khi đã thống nhất **POST/PUT phải chặn lưu nếu bất kỳ bước nào không có người duyệt**, kể cả quy trình chưa kích hoạt.

Tài liệu liên quan:

- [API contract TASK-38/TASK-44](./task38-44-ui-api-contract.md).
- [Báo cáo review và kiểm thử TASK-43](./task43-review.md).
- [Thiết kế dữ liệu và migration TASK-41](./task41.md).
- [Dữ liệu mẫu TASK-42](./task42.md).
- [Thống nhất nghiệp vụ Sprint 2](./sprint2-approval-and-ui-spec.md).

---

## 1. Chức năng và phạm vi

TASK-43 quản lý **cấu hình** quy trình phê duyệt, gồm:

1. Xem danh sách cấu hình mới nhất và xem một phiên bản cụ thể.
2. Tạo quy trình theo loại hồ sơ.
3. Sửa tên, trạng thái kích hoạt và toàn bộ danh sách bước; hỗ trợ thêm, bỏ, đổi thứ tự bước qua một request PUT.
4. Cấu hình mỗi bước theo **User cụ thể** hoặc **Role + Department**.
5. Đếm người phù hợp; kiểm tra dữ liệu và chặn lưu bước không có người duyệt.
6. Tạo phiên bản mới khi sửa, giữ nguyên definition/bước mà các workflow instance cũ đang tham chiếu.
7. Bảo đảm **tối đa một quy trình Active cho mỗi loại hồ sơ**, có xử lý xung đột cập nhật.
8. Trả cảnh báo khi nhân sự của cấu hình đã lưu thay đổi.

TASK-43 **chưa cung cấp API vận hành** như submit, inbox, approve, reject, request revision hoặc timeline. Việc có bảng `workflow_instances`, `workflow_history`, `idempotency_records` không đồng nghĩa các API này đã hoàn thành. TASK-43 cũng chưa chọn người theo tải công việc, chưa tạo phiên duyệt và chưa đồng bộ trạng thái hợp đồng.

`onReject` hiện được kiểm tra và lưu như một thuộc tính cấu hình; TASK-43 không thực thi hành động từ chối trên hồ sơ.

## 2. Thông tin chung và quyền truy cập

- Base path: `/api/v1/workflow`.
- URL chạy local theo profile `http`: `http://localhost:5210`.
- JSON dùng **camelCase**; ID là UUID; enum dùng tên chuỗi.
- POST/PUT gửi `Content-Type: application/json`.
- Tất cả API cấu hình và đếm người yêu cầu:

```http
Authorization: Bearer <access_token>
```

Policy `WorkflowConfigure` yêu cầu đăng nhập và thỏa **một trong hai** điều kiện:

- Có role `ADMIN`.
- Có claim `permission` với giá trị `workflow.configure`.

Điều kiện này áp dụng cả GET, POST và PUT. Role `MANAGER` hoặc `DIRECTOR` riêng lẻ không tự có quyền cấu hình. Riêng `/info` được gọi không cần đăng nhập.

POST/PUT còn lấy ID người thực hiện từ `ClaimTypes.NameIdentifier` hoặc `sub` để ghi `CreatedBy`/`UpdatedBy`; claim ID không hợp lệ trả `401`.

## 3. Các endpoint đã có

| Method | Endpoint | Quyền | Thành công |
|---|---|---|---|
| GET | `/api/v1/workflow/info` | Public | `200`, thông tin module |
| GET | `/api/v1/workflow/definitions` | `WorkflowConfigure` | `200`, `WorkflowDefinitionDto[]` |
| GET | `/api/v1/workflow/definitions/{id}` | `WorkflowConfigure` | `200`, `WorkflowDefinitionDto` |
| POST | `/api/v1/workflow/definitions` | `WorkflowConfigure` | `201`, DTO mới và header `Location` |
| PUT | `/api/v1/workflow/definitions/{id}` | `WorkflowConfigure` | `200`, DTO phiên bản mới |
| GET | `/api/v1/workflow/count-assignees` | `WorkflowConfigure` | `200`, `{ "count": N }` |

Không có endpoint riêng để kích hoạt, xóa definition hoặc CRUD từng step. Thay đổi kích hoạt và danh sách bước được gửi bằng **PUT đầy đủ**.

### 3.1. Thông tin module

```http
GET /api/v1/workflow/info
```

Response `200`:

```json
{
  "module": "Workflow",
  "status": "Active",
  "description": "API cấu hình quy trình phê duyệt và phiên bản (TASK-43)",
  "endpoints": [
    "GET /api/v1/workflow/info",
    "GET /api/v1/workflow/definitions",
    "GET /api/v1/workflow/definitions/{id}",
    "POST /api/v1/workflow/definitions",
    "PUT /api/v1/workflow/definitions/{id}",
    "GET /api/v1/workflow/count-assignees"
  ]
}
```

`status: "Active"` ở đây là nhãn thông tin module, không xác nhận đã có đầy đủ engine phê duyệt.

### 3.2. Danh sách và chi tiết

`GET /definitions` trả mảng trực tiếp, không có đối tượng phân trang bọc ngoài:

- Chỉ lấy **version lớn nhất của mỗi `code`**, gồm cả bản inactive.
- Sắp definition theo `code`; các bước trong mỗi DTO theo `stepOrder`.
- Không có API lọc/phân trang riêng trong TASK-43; TASK-44 lọc loại hồ sơ ở client.
- Không dùng endpoint danh sách để lấy toàn bộ lịch sử phiên bản.

`GET /definitions/{id}` trả một version cụ thể, kể cả version cũ đã inactive. UUID hợp lệ nhưng không tồn tại trả `404`; ID trên URL không khớp route `{id:guid}` cũng không tìm được route.

Cấu trúc từng phần tử response được minh họa đầy đủ ở mục 5.

## 4. DTO và quy tắc dữ liệu

### 4.1. Enum

| Trường | Giá trị dùng khi tích hợp |
|---|---|
| `entityType` | `Contract`, `Addendum`, `PriceList`, `PaymentStatement` |
| `assigneeType` | `User`, `RoleInDepartment` |
| `onReject` | `Rejected`, `RevisionRequested` |

### 4.2. `WorkflowDefinitionRequest`

| Trường | Kiểu JSON | Ý nghĩa và kiểm tra |
|---|---|---|
| `id` | UUID hoặc bỏ qua | POST bỏ qua; PUT nếu gửi phải khớp ID trên URL |
| `code` | string | Bắt buộc, không trắng, tối đa **50** ký tự; không đổi khi PUT |
| `entityType` | string enum | Bắt buộc; không đổi khi PUT |
| `name` | string | Bắt buộc, không trắng, tối đa **150** ký tự |
| `version` | integer | POST là **1**, mặc định 1 nếu bỏ qua; PUT gửi đúng version vừa đọc, không tự tăng |
| `isActive` | boolean | Mặc định false; là trạng thái mong muốn của version mới |
| `steps` | array | Bắt buộc có ít nhất một bước hợp lệ; là toàn bộ cấu hình bước cần lưu |

`code`, tên definition và tên bước được trim khi lưu. API không tự sinh mã quy trình; code đã tồn tại không được POST lần nữa để tạo cùng chuỗi phiên bản.

### 4.3. `WorkflowStepRequest`

| Trường | Kiểu JSON | Ý nghĩa và kiểm tra |
|---|---|---|
| `id` | UUID hoặc bỏ qua | POST bỏ qua; PUT có thể gửi ID bước của version đang sửa, hoặc bỏ qua khi thêm bước |
| `stepOrder` | integer | Các bước phải có thứ tự liên tiếp `1..N`, không trùng/khuyết số |
| `name` | string | Bắt buộc, không trắng, tối đa **150** ký tự |
| `assigneeType` | string enum | Mặc định `RoleInDepartment` nếu bỏ qua |
| `assigneeUserId` | UUID hoặc null | Bắt buộc khi dùng `User`; không được là UUID rỗng |
| `assigneeRoleId` | UUID hoặc null | Bắt buộc khi dùng `RoleInDepartment`; không được là UUID rỗng |
| `assigneeDepartmentId` | UUID hoặc null | Bắt buộc khi dùng `RoleInDepartment`; không được là UUID rỗng |
| `onReject` | string enum | Mặc định `RevisionRequested` nếu bỏ qua |

Hai cách cấu hình phải tách biệt:

| Chế độ | Trường có giá trị | Trường phải null/bỏ qua |
|---|---|---|
| `User` | `assigneeUserId` | `assigneeRoleId`, `assigneeDepartmentId` |
| `RoleInDepartment` | `assigneeRoleId`, `assigneeDepartmentId` | `assigneeUserId` |

Role phải tồn tại; Department phải tồn tại và hoạt động. Schema Role hiện không có `isActive`. User cụ thể phải đang hoạt động để có count bằng 1. Với Role + Department, phải có ít nhất một user hoạt động thỏa cả hai điều kiện.

PUT không được gửi ID bước của definition/version khác hoặc gửi trùng ID bước. Những bước cũ không xuất hiện trong request chỉ bị bỏ khỏi **version mới**, không bị xóa khỏi lịch sử.

### 4.4. Response DTO

`WorkflowDefinitionDto` gồm `id`, `code`, `entityType`, `name`, `version`, `isActive`, `steps`, `warnings`.

- `steps` là `WorkflowStepDto[]`: có đầy đủ các trường của bước ở trên và ID do server cấp.
- `warnings` là `WorkflowConfigurationWarning[]`, mỗi phần tử có `stepOrder: number`, `detail: string`.
- DTO không trả entity navigation, danh sách instance, trường audit hoặc `RowVersion/xmin`.
- Client dùng **ID + version trong response** cho lần PUT tiếp theo, không tự tạo ID definition/bước.

## 5. Ví dụ tạo, sửa và kích hoạt

Các JSON sau dùng đúng cấu trúc API hiện có. ID user/role/phòng ban lấy từ hằng số seed Development trong `QtkdDataSeeder.Ids`; ID definition và step do server sinh trong response là **giá trị minh họa**, phải thay bằng ID trả về trên máy đang chạy. Không coi đây là bản chụp response từ một lần gọi API mới.

Điều kiện chạy ví dụ: dữ liệu TASK-42 đã được seed, nhân sự mẫu còn hoạt động/đúng vai trò và mã `ADDENDUM_APPROVAL_DEMO` chưa tồn tại. Trên database đã chỉnh sửa, cần lấy lại ID từ Identity và kiểm tra count trước.

### 5.1. POST tạo bản inactive có hai cách cấu hình người duyệt

```http
POST /api/v1/workflow/definitions
Authorization: Bearer <access_token>
Content-Type: application/json
```

```json
{
  "code": "ADDENDUM_APPROVAL_DEMO",
  "entityType": "Addendum",
  "name": "Duyệt phụ lục mẫu",
  "version": 1,
  "isActive": false,
  "steps": [
    {
      "stepOrder": 1,
      "name": "Quản lý Kinh doanh",
      "assigneeType": "RoleInDepartment",
      "assigneeUserId": null,
      "assigneeRoleId": "019318a0-0030-7000-8000-000000000030",
      "assigneeDepartmentId": "019318a0-0002-7000-8000-000000000002",
      "onReject": "RevisionRequested"
    },
    {
      "stepOrder": 2,
      "name": "Pháp chế",
      "assigneeType": "User",
      "assigneeUserId": "019318a0-0500-7000-8000-000000000500",
      "assigneeRoleId": null,
      "assigneeDepartmentId": null,
      "onReject": "Rejected"
    }
  ]
}
```

Response `201 Created`, kèm `Location` trỏ đến `GET /definitions/{id}` của bản mới:

```json
{
  "id": "019b0000-1000-7000-8000-000000000001",
  "code": "ADDENDUM_APPROVAL_DEMO",
  "entityType": "Addendum",
  "name": "Duyệt phụ lục mẫu",
  "version": 1,
  "isActive": false,
  "steps": [
    {
      "id": "019b0000-1100-7000-8000-000000000001",
      "stepOrder": 1,
      "name": "Quản lý Kinh doanh",
      "assigneeType": "RoleInDepartment",
      "assigneeUserId": null,
      "assigneeRoleId": "019318a0-0030-7000-8000-000000000030",
      "assigneeDepartmentId": "019318a0-0002-7000-8000-000000000002",
      "onReject": "RevisionRequested"
    },
    {
      "id": "019b0000-1100-7000-8000-000000000002",
      "stepOrder": 2,
      "name": "Pháp chế",
      "assigneeType": "User",
      "assigneeUserId": "019318a0-0500-7000-8000-000000000500",
      "assigneeRoleId": null,
      "assigneeDepartmentId": null,
      "onReject": "Rejected"
    }
  ],
  "warnings": []
}
```

`GET /definitions/{id}` trả cùng cấu trúc; `GET /definitions` trả mảng chứa các DTO như trên. Warnings được tính lại theo nhân sự tại thời điểm đọc, nên có thể khác lần POST.

### 5.2. PUT sửa tên, kích hoạt và bỏ một bước

Giả sử muốn bỏ bước Pháp chế trong ví dụ trên, đổi tên quy trình và kích hoạt. Gửi **toàn bộ cấu hình mong muốn**, không chỉ gửi `{ "isActive": true }`:

```http
PUT /api/v1/workflow/definitions/019b0000-1000-7000-8000-000000000001
Authorization: Bearer <access_token>
Content-Type: application/json
```

```json
{
  "id": "019b0000-1000-7000-8000-000000000001",
  "code": "ADDENDUM_APPROVAL_DEMO",
  "entityType": "Addendum",
  "name": "Duyệt phụ lục qua Quản lý Kinh doanh",
  "version": 1,
  "isActive": true,
  "steps": [
    {
      "id": "019b0000-1100-7000-8000-000000000001",
      "stepOrder": 1,
      "name": "Quản lý Kinh doanh",
      "assigneeType": "RoleInDepartment",
      "assigneeUserId": null,
      "assigneeRoleId": "019318a0-0030-7000-8000-000000000030",
      "assigneeDepartmentId": "019318a0-0002-7000-8000-000000000002",
      "onReject": "RevisionRequested"
    }
  ]
}
```

Response `200 OK` có ID definition và ID bước **mới**:

```json
{
  "id": "019b0000-2000-7000-8000-000000000001",
  "code": "ADDENDUM_APPROVAL_DEMO",
  "entityType": "Addendum",
  "name": "Duyệt phụ lục qua Quản lý Kinh doanh",
  "version": 2,
  "isActive": true,
  "steps": [
    {
      "id": "019b0000-2100-7000-8000-000000000001",
      "stepOrder": 1,
      "name": "Quản lý Kinh doanh",
      "assigneeType": "RoleInDepartment",
      "assigneeUserId": null,
      "assigneeRoleId": "019318a0-0030-7000-8000-000000000030",
      "assigneeDepartmentId": "019318a0-0002-7000-8000-000000000002",
      "onReject": "RevisionRequested"
    }
  ],
  "warnings": []
}
```

Điều kiện kích hoạt: chưa có definition Active khác cùng `entityType`. Nếu có, trả `409`; API không tự tắt quy trình khác. Muốn tắt quy trình, PUT cấu hình đầy đủ của bản mới nhất với `isActive=false`; các bước vẫn phải có người duyệt.

## 6. Đếm người, chặn count bằng 0 và warnings

### 6.1. Query đếm người

Theo User:

```http
GET /api/v1/workflow/count-assignees?assigneeType=User&userId=019318a0-0500-7000-8000-000000000500
```

Theo Role + Department:

```http
GET /api/v1/workflow/count-assignees?assigneeType=RoleInDepartment&roleId=019318a0-0030-7000-8000-000000000030&departmentId=019318a0-0002-7000-8000-000000000002
```

Response `200`, ví dụ khi có hai Manager Kinh doanh hoạt động:

```json
{ "count": 2 }
```

| Chế độ | Cách đếm hiện tại |
|---|---|
| `User` | 1 nếu user tồn tại và `IsActive=true`, ngược lại 0; không lọc thêm phòng ban trong chế độ này |
| `RoleInDepartment` | User hoạt động, đúng phòng ban đang hoạt động, có Role tương ứng; đếm user, không đếm số bản ghi vai trò |

Query dùng `userId`/`roleId`/`departmentId`, khác tên trường `assigneeUserId`/`assigneeRoleId`/`assigneeDepartmentId` trong body definition. Thiếu ID bắt buộc, sai GUID, enum không hợp lệ hoặc trộn hai chế độ trả `400`. Query hợp lệ nhưng không có người phù hợp trả **200 với count 0**, không phải lỗi 400.

### 6.2. POST/PUT có bước count bằng 0

Backend đếm lại từng bước khi lưu, không tin số đếm cũ của client. Quy tắc áp dụng cho **mọi bước**, cả hai chế độ và cả hai giá trị `isActive`.

Nếu bước 2 và 3 không có người duyệt, phần nội dung lỗi `400` là:

```json
{
  "status": 400,
  "title": "Dữ liệu không hợp lệ",
  "detail": "Bước 2 ('Pháp chế'): không có người duyệt phù hợp (count = 0). Bước 3 ('Giám đốc'): không có người duyệt phù hợp (count = 0).",
  "errors": {
    "steps[1].assignee": [
      "Bước 2 ('Pháp chế'): không có người duyệt phù hợp (count = 0)."
    ],
    "steps[2].assignee": [
      "Bước 3 ('Giám đốc'): không có người duyệt phù hợp (count = 0)."
    ]
  }
}
```

Ví dụ đã lược các trường chung như `type`, `instance`, `traceId`, `timestamp`. Số trong `steps[index]` là chỉ số mảng bắt đầu từ 0; số bước trong thông báo là `stepOrder` bắt đầu từ 1.

Validation này chạy **trước mọi thao tác ghi**: không tạo definition/version/bước mới, không tắt bản Active cũ. Nếu role/phòng ban không tồn tại hoặc phòng ban ngừng hoạt động, API cũng trả `400` có ngữ cảnh bước, nhưng lỗi có thể mang key cụ thể như `steps[1].assigneeDepartmentId`.

### 6.3. Warnings khi đọc cấu hình cũ

Sau một lần lưu hợp lệ, nhân sự có thể bị khóa, gỡ vai trò hoặc chuyển phòng ban. GET danh sách/chi tiết vẫn trả `200`, kèm cảnh báo được tính lại:

```json
[
  {
    "stepOrder": 2,
    "detail": "Chưa có người duyệt phù hợp cho bước này."
  }
]
```

Đây là giá trị của trường `warnings` trong DTO, không phải response độc lập. Warnings không được lưu thành một bản lịch sử riêng. GET vẫn đọc được cấu hình có count bằng 0; POST/PUT cấu hình đó sẽ bị chặn cho đến khi có nhân sự phù hợp hoặc đã sửa bước hợp lệ.

## 7. Versioning, transaction và concurrency

1. POST tạo version 1 với ID definition và các ID step mới.
2. PUT luôn tạo version kế tiếp, kể cả khi chỉ đổi `isActive` hoặc gửi lại cấu hình không đổi.
3. Bản cũ chuyển inactive; bản mới nhận `isActive` từ request. `code`/`entityType` giữ nguyên để nhận diện chuỗi phiên bản.
4. Giữ nguyên nội dung các bước cũ, `DefinitionId` của instance cũ và `StepDefinitionId` của step instance cũ. Không di chuyển các instance đang chạy sang version mới.
5. PUT nhắm bản đã có version mới hơn hoặc gửi sai `version` trả `409`. Sau PUT thành công, dùng ID/version **mới** trong response; gửi lại URL cũ không phải thao tác retry idempotent.
6. PostgreSQL thực hiện tắt bản cũ trước rồi chèn bản mới trong cùng transaction. Nếu lần ghi sau lỗi, transaction rollback để không mất bản Active trước đó.

Các ràng buộc liên quan:

| Ràng buộc | Tác dụng |
|---|---|
| `uq_workflow_definitions_code_version` | Không trùng code/version |
| `uq_workflow_definitions_entity_type_active` | Tối đa một Active cho mỗi loại hồ sơ, kể cả khi nhiều request đồng thời |
| `uq_workflow_step_definitions_definition_id_step_order` | Không trùng thứ tự bước trong một definition |
| `xmin` / `RowVersion` | Phát hiện hai request cùng cập nhật một definition |
| CHECK assignee và FK | Chặn cấu hình sai chế độ hoặc tham chiếu không tồn tại ở tầng DB |

Service chuyển lỗi optimistic concurrency, unique violation và FK violation khi lưu sang `409`. Không bỏ các constraint để tránh xung đột. Quy tắc là **tối đa một**, không bắt buộc luôn có một Active: hệ thống cho phép một loại hồ sơ chưa có bản Active.

## 8. HTTP status và cách xử lý

| Status | Tình huống điển hình | Cách xử lý ở client |
|---|---|---|
| `400` | Thiếu/sai dữ liệu, bước rỗng, thứ tự sai, sai mode, count 0, thay code/entityType khi PUT, ID body không khớp URL | Hiển thị `detail` hoặc các giá trị `errors`; sửa cấu hình/nhân sự rồi gửi lại |
| `401` | Chưa có token hợp lệ hoặc ID người thực hiện trong token không hợp lệ | Đăng nhập/làm mới phiên theo luồng Identity |
| `403` | Token hợp lệ nhưng thiếu role ADMIN và permission `workflow.configure` | Kiểm tra phân quyền; không tự retry cùng request |
| `404` | Không tìm thấy definition hoặc URL không khớp route | Tải lại danh sách, kiểm tra ID/URL |
| `409` | Code trùng, Active trùng, sai/bản version cũ, cập nhật đồng thời, danh mục bị xóa trong lúc lưu, giới hạn số version | Tải lại dữ liệu; đối chiếu bản mới trước khi chỉnh tiếp; không tự tăng version hay ghi đè |

Lỗi nghiệp vụ qua `GlobalExceptionHandler` có dạng ProblemDetails với `title`, `status`, `detail` và thông tin trace; validation có thêm `errors`. Lỗi model binding/DataAnnotations cũng có thể dùng ValidationProblemDetails với key khác. `401`/`403` do middleware xác thực/phân quyền không được bảo đảm luôn có body như lỗi nghiệp vụ; client cần fallback theo HTTP status.

Nếu validation và xung đột cùng tồn tại, không nên dựa vào một thứ tự ưu tiên cố định: code hiện tìm definition và validation trước khi kiểm tra xung đột version/Active.

## 9. Frontend TASK-44 sử dụng API như thế nào

Source chính:

- [WorkflowConfigurationPage.tsx](../../src/Web/src/pages/WorkflowConfigurationPage.tsx).
- [api.ts](../../src/Web/src/services/api.ts).
- [types/workflow.ts](../../src/Web/src/types/workflow.ts).

| Thao tác giao diện | Hàm/API hiện sử dụng |
|---|---|
| Mở trang | `getWorkflowDefinitions()` → GET definitions |
| Tải danh mục user/role | `getUsers()`, `getRoles()` của Identity |
| Chọn người hoặc Role + Department | `getWorkflowAssigneeCount()` → GET count-assignees, debounce 250 ms |
| Tạo mới | `saveWorkflowDefinition(definition, true)` → POST definitions |
| Sửa/kích hoạt/thay đổi bước | `saveWorkflowDefinition(definition, false)` → PUT definitions/{id} |

Luồng hiện tại:

1. Tải danh sách; lọc loại hồ sơ phía client. Form sửa dùng definition đã tải, chưa gọi riêng GET chi tiết.
2. Thêm/bỏ/di chuyển bước trên form; trước khi gửi, gán lại `stepOrder=index+1` và trim tên bước.
3. Chặn lưu nếu có số đếm bằng 0; backend vẫn kiểm tra lại để xử lý nhân sự thay đổi sau lần đếm.
4. Với lỗi API, `readError()` ưu tiên `detail`, sau đó ghép `errors`; trang hiển thị qua `formError`. Lỗi chỉ rõ từng bước ở mục 6 dùng được với cơ chế này.
5. Sau khi lưu, thay dòng cũ bằng `saved`, cập nhật `selectedDefinition` và `draft` bằng response. Cách này đã xử lý ID/version mới, không cần tự tăng version.

Trạng thái tích hợp cần lưu ý:

- Form **hiện đã giới hạn code 50 ký tự** và khóa code/entityType khi sửa. Nhận xét về `maxLength=100` trong contract/báo cáo cũ là thông tin trước đó, không còn đúng với source đang bàn giao.
- Frontend hỗ trợ response count dạng số hoặc `{count}`, nhưng backend hiện trả `{count}`.
- Phòng ban được suy ra từ `user.department`; danh mục phòng ban chưa có nhân sự không hiện đầy đủ. TASK-43 không bổ sung API danh mục phòng ban.
- `WorkflowDefinitionDto` bên TypeScript hiện chưa khai báo `warnings`, và trang chưa có phần hiển thị warnings server riêng. Đây là việc phối hợp tiếp với TASK-44, không phải tính năng UI đã hoàn thành.
- Backend cho phép permission `workflow.configure` dù không có role ADMIN; menu TASK-44 hiện chỉ hiện cho ADMIN. User có quyền backend chưa chắc thấy menu.
- Khi nhận `409`, trang hiện hiển thị lỗi, chưa có nút tải lại dữ liệu riêng. Người dùng cần tải lại trang/danh sách trước khi sửa tiếp.

## 10. Cách chạy local và gọi thử

Chạy lệnh từ thư mục gốc repo. Cần .NET SDK 10 và PostgreSQL; xem thêm [README](../../README.md) về cấu hình máy và hạ tầng.

### 10.1. Khởi động API

```powershell
docker compose up -d postgres
dotnet restore QtkdSolution.sln
dotnet build QtkdSolution.sln --no-restore
dotnet run --project src/Api/Qtkd.Api.csproj --launch-profile http
```

Lệnh Docker ở trên chỉ khởi động PostgreSQL, để chạy API bằng dotnet ở cổng 5210. Nếu dùng PostgreSQL cài sẵn, bỏ lệnh Docker và đặt connection string phù hợp, ví dụ trước khi chạy API:

```powershell
$env:ConnectionStrings__DefaultConnection = 'Host=localhost;Port=5432;Database=qtkd_db;Username=postgres;Password=<mat_khau_local>'
```

Profile `http` dùng môi trường Development. `PersistenceExtensions` mặc định chạy migration khi Development và seed dữ liệu mẫu, trừ khi tắt bằng `Database:MigrateOnStartup`/`Database:SeedOnStartup`. Seed chỉ chạy trong Development. Migration thuộc `QtkdDbContext` thống nhất trong project API; không dùng `EnsureCreated` hoặc tạo migration độc lập cho `WorkflowDbContext`.

Swagger: `http://localhost:5210/swagger`. Đăng nhập qua Identity để lấy token, ví dụ dữ liệu seed Development chưa bị thay đổi:

```http
POST /api/v1/identity/login
Content-Type: application/json
```

```json
{ "username": "admin", "password": "Password123!" }
```

Dùng `accessToken` trong response cho nút Authorize của Swagger hoặc header Bearer. Đây là tài khoản/mật khẩu mẫu Development theo seeder, không phải thông tin cấu hình production.

### 10.2. Chạy giao diện để tích hợp

Trong terminal khác:

```powershell
cd src/Web
npm install
npm run dev
```

Đăng nhập tài khoản ADMIN và mở menu cấu hình quy trình. API base URL của frontend mặc định là `http://localhost:5210`, có thể cấu hình qua `VITE_API_BASE_URL`.

## 11. Kiểm thử và kết quả mới nhất

### 11.1. Lệnh chạy

Sau khi restore dependencies:

```powershell
dotnet build QtkdSolution.sln --no-restore
dotnet test QtkdSolution.sln --no-restore
```

Chạy riêng nhóm API InMemory:

```powershell
dotnet test tests/IntegrationTests/Qtkd.IntegrationTests.csproj --no-restore --filter 'FullyQualifiedName~WorkflowConfigurationApiTests'
```

Để chạy PostgreSQL **thật**, cần có server test đang hoạt động và user có quyền tạo database. Thay các giá trị dưới đây theo máy của mình:

```powershell
$env:TASK43_POSTGRES_CONNECTION = 'Host=127.0.0.1;Port=5432;Database=postgres;Username=postgres;Password=<mat_khau_test>'
dotnet test tests/IntegrationTests/Qtkd.IntegrationTests.csproj --no-restore --filter 'Database=PostgreSQL'
dotnet test QtkdSolution.sln --no-restore
```

`PostgresWorkflowFixture` dùng kết nối admin tới database `postgres`, tự tạo database `qtkd_task43_test_<UUID>`, chạy migration/seed và gọi API qua TestServer; khi xong xóa riêng database ngẫu nhiên đó. Fixture không chạy API test trên database nghiệp vụ được ghi trong connection string. Không có biến `TASK43_POSTGRES_CONNECTION` thì **10 test PostgreSQL bị skip rõ ràng**, không tự đổi sang InMemory. Cụm test cổng 55443 dùng trong lần kiểm thử trước đã dừng; các lệnh test không tự khởi động server PostgreSQL.

### 11.2. Kết quả gần nhất đã xác nhận ngày 03/12/2026

Các số liệu sau lấy từ báo cáo review và log `validation-build.log`/`validation-tests.log` của lượt sửa validation trước đó; lượt viết tài liệu này **không chạy lại build/test**.

| Nhóm | Môi trường | Kết quả |
|---|---|---|
| Build `--no-restore` | .NET 10 | Thành công, **0 lỗi, 0 cảnh báo** |
| `WorkflowConfigurationApiTests` | HTTP + EF InMemory | **42/42 đạt** |
| `WorkflowConfigurationServiceTests` | InMemory và giả lập exception | **3/3 đạt** |
| `WorkflowSchemaUnitTests` + `WorkflowSchemaTests` | Metadata EF/Npgsql, không kết nối DB | **5 + 3 đạt** |
| `WorkflowConfigurationPostgresTests` | PostgreSQL **18.6 thật** trên Windows | **10/10 đạt** |
| Toàn solution, gồm các nhóm trên | Unit **203** + integration **98** | **301/301 đạt**, không skip khi bật PostgreSQL |

Không cộng các dòng thành tổng mới: các nhóm TASK-43 đã nằm trong số 301. Chưa kiểm thử PostgreSQL 16 theo Docker Compose ở lần review này.

Nhóm PostgreSQL thật đã kiểm chứng:

- Migration từ DB trống và schema sáu bảng Workflow: cột/kiểu/nullability, index/predicate, CHECK, FK; không có model change hoặc migration pending.
- Versioning khi sửa Active, thêm/bỏ/đổi thứ tự bước và giữ nguyên instance/bước cũ.
- Lỗi FK thật ở lần SaveChanges thứ hai làm rollback việc tắt bản Active cũ.
- Hai request tạo đồng thời cùng loại hồ sơ/cùng code: chỉ một thành công; request còn lại nhận 409.
- Hai request sửa cùng version: `xmin` phát hiện xung đột, không mất cập nhật.
- SQL trực tiếp kiểm chứng constraint, không dựa vào validation của API.
- Count theo Identity thật và GET warnings sau khi khóa nhân sự.
- POST/PUT × active/inactive × User/Role + Department: lỗi 400 nêu rõ nhiều bước thiếu người, không ghi definition/bước/version; bản Active cũ giữ cả Active, xmin và UpdatedAt.
- Phân quyền, validation và HTTP status.

InMemory không chứng minh được transaction/constraint PostgreSQL. Các test service giả lập exception chỉ kiểm tra việc chuyển lỗi sang HTTP 409.

## 12. Lưu ý cho người phát triển Workflow tiếp theo

### 12.1. Các file nên đọc trước

| File/thư mục | Vai trò |
|---|---|
| [WorkflowController.cs](../../src/Modules/Workflow/Controllers/WorkflowController.cs) | Route, policy, status thành công, thông tin module |
| [WorkflowConfigurationDtos.cs](../../src/Modules/Workflow/DTOs/WorkflowConfigurationDtos.cs) | Request/query/response DTO |
| [WorkflowConfigurationService.cs](../../src/Modules/Workflow/Services/WorkflowConfigurationService.cs) | Validation, đếm người, versioning, transaction, warnings |
| [WorkflowModuleExtensions.cs](../../src/Modules/Workflow/Extensions/WorkflowModuleExtensions.cs) | Đăng ký service và policy |
| [WorkflowEntities.cs](../../src/Modules/Workflow/Entities/WorkflowEntities.cs) | Entities và enum |
| [WorkflowDbContext.cs](../../src/Modules/Workflow/Persistence/WorkflowDbContext.cs), [Configurations](../../src/Modules/Workflow/Persistence/Configurations) | Model module Workflow |
| [QtkdDbContext.cs](../../src/Api/Persistence/QtkdDbContext.cs), [Migrations](../../src/Api/Migrations) | Model thống nhất, FK liên module, migration |
| [QtkdDataSeeder.cs](../../src/Api/Persistence/QtkdDataSeeder.cs) | Dữ liệu mẫu và ID cố định |
| [WorkflowConfigurationApiTests.cs](../../tests/IntegrationTests/WorkflowConfigurationApiTests.cs) | Test HTTP InMemory |
| [WorkflowConfigurationPostgresTests.cs](../../tests/IntegrationTests/WorkflowConfigurationPostgresTests.cs), [PostgresWorkflowFixture.cs](../../tests/IntegrationTests/PostgresWorkflowFixture.cs) | Test DB thật, fixture, barrier và lỗi ghi dùng cho test |

### 12.2. Những nguyên tắc cần giữ

1. **Definition khác instance.** Khi bổ sung submit/engine, chọn bản Active cho lần chạy mới; giữ tham chiếu version đã chọn cho lần chạy đang có. Không sửa ngược bước của version cũ để thay đổi luồng đang chạy.
2. **Không dùng count làm người được giao.** API hiện chỉ đếm; thuật toán chọn đúng một người và kiểm tra người được giao khi duyệt thuộc phần phát triển tiếp.
3. **Kiểm tra lại nhân sự ở thời điểm sử dụng.** Count lúc cấu hình không bảo đảm nhân sự vẫn còn phù hợp lúc gửi/xử lý hồ sơ. Không suy diễn validation TASK-43 đã thay cho kiểm tra của engine.
4. **Giữ transaction và constraint.** Không tách việc tắt bản cũ/chèn bản mới thành hai thao tác commit riêng; không bỏ unique Active hoặc `xmin`.
5. **Không ghi đè sau 409.** Tải lại version mới nhất và để người dùng quyết định thay đổi cần gửi tiếp. TASK-43 chưa có cơ chế tự merge hoặc Idempotency-Key cho POST/PUT cấu hình.
6. **Không mặc định luôn có Active.** Có thể không có quy trình Active cho một loại hồ sơ; API vận hành sau này cần xử lý trường hợp này.
7. **Migration và seed có chủ sở hữu.** Mở rộng schema qua model thống nhất/API migrations và review với người phụ trách TASK-41/TASK-42; không sửa migration đã áp dụng chỉ để làm test qua.
8. **Giữ phân biệt 400/409.** Thiếu người ở validation cấu hình là 400; xung đột đồng thời hoặc constraint phát sinh trong lúc ghi là 409. GET count và GET warnings vẫn hoạt động khi nhân sự thiếu.
9. **Giữ kiểm thử PostgreSQL thật.** Khi sửa logic lưu, chạy lại các ca rollback, unique, concurrency và no-write-on-400; interceptor/barrier trong fixture chỉ phục vụ test, không đăng ký vào runtime API.
10. **Đồng bộ dependency khi kiểm thử.** Integration test đã ghim `Microsoft.EntityFrameworkCore.Relational` 10.0.14 để khớp API và tránh MSB3277 do chọn 10.0.4; không tự nâng provider/hạ EF Core toàn solution khi chưa kiểm tra ảnh hưởng.

Tài liệu này chỉ bàn giao các API cấu hình hiện có. Khi triển khai thêm submit/inbox/approve/reject, cần bổ sung controller/service, kiểm thử và contract tương ứng trước khi coi các API đó là chức năng đã hoàn thành.
