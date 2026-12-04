# API contract cho giao diện Task 38 và Task 44

Tài liệu này mô tả các request/response mà giao diện hiện gọi để triển khai màn hình **Quản lý người dùng** và **Cấu hình quy trình**.

## Trạng thái API trong repository

| API | Trạng thái |
|---|---|
| `GET /api/v1/identity/users`, `GET /api/v1/identity/roles` | Đã có |
| `POST /api/v1/identity/users`, `PUT .../{id}/status`, `PUT .../{id}/department`, `PUT .../{id}/roles` | Đã có |
| `PUT /api/v1/identity/users/{id}` để sửa hồ sơ | **Chưa có** |
| API danh mục phòng ban | **Chưa có**; giao diện hiện suy ra phòng ban từ danh sách user |
| API cấu hình workflow và đếm người phù hợp | **Đã triển khai TASK-43**: GET danh sách/chi tiết, POST, PUT definitions và GET count-assignees; xem quy tắc phiên bản bên dưới |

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

#### `GET /api/v1/workflow/definitions`

Trả về `WorkflowDefinitionDto[]`, kèm `steps` đầy đủ, sắp theo `stepOrder`. Chỉ trả phiên bản mới nhất của mỗi `code` để giao diện không chỉnh nhầm bản cũ. Giao diện lọc theo loại hồ sơ phía client và hiển thị nhãn `Đang áp dụng` khi `isActive=true`.

`GET /api/v1/workflow/definitions/{id}` trả `200` với một phiên bản cụ thể, bao gồm bản lịch sử; `404` khi không tìm thấy. Các response definition có thêm `warnings: [{stepOrder, detail}]`, rỗng khi không có cảnh báo thiếu người phù hợp.

### Tạo và cập nhật

#### `POST /api/v1/workflow/definitions`

Nhận workflow definition không có `id`; `version` là `1` (mặc định khi bỏ qua). Trả `201 Created`, header `Location` trỏ đến API chi tiết và definition mới. Code đã tồn tại trả `409`.

#### `PUT /api/v1/workflow/definitions/{id}`

Nhận toàn bộ definition và danh sách `steps` thay thế hoàn chỉnh. Mỗi lần lưu tạo definition mới với **ID mới**, `version = version cũ + 1` và các step có **ID mới**; bước bị loại chỉ không xuất hiện ở bản mới. Definition/bước cũ vẫn được giữ để workflow instance đang chạy tiếp tục tham chiếu đúng cấu hình cũ. Bản cũ chuyển inactive và bản mới nhận `isActive` từ request trong cùng transaction.

Client gửi lại `version` vừa đọc, không tự tăng; dùng ID/version trong response cho lần sửa tiếp theo. Sửa bản đã có phiên bản kế tiếp hoặc gửi sai version trả `409`. Nếu gửi `id` trong body thì phải khớp URL (`400` khi sai). Step ID gửi lên phải thuộc bản đang sửa và không trùng; có thể bỏ ID cho bước mới. Thêm/xóa/sắp thứ tự bước được thực hiện thông qua PUT này, không cần endpoint bước riêng.

`code` và `entityType` định danh chuỗi phiên bản, không thay đổi khi PUT (`400`); muốn đổi hai trường này cần tạo quy trình mới với code mới. Source TASK-44 hiện đã khóa hai trường này khi sửa (`disabled={!!selectedDefinition}`), phù hợp backend. `name`, `isActive` và toàn bộ cấu hình bước được thay đổi bình thường. Kích hoạt/tắt quy trình dùng PUT đầy đủ với `isActive=true/false`; không tự tắt một quy trình khác để kích hoạt quy trình mới.

Validation tối thiểu:

- `code`, `name` không rỗng; `version >= 1`.
- Có ít nhất một step; mỗi step có `name` và `stepOrder` liên tiếp từ `1`.
- Người xử lý đúng theo `assigneeType` như mô tả trên.
- Không có hơn một definition `isActive=true` cho cùng `entityType`. Trả `409 Conflict` nếu vi phạm hoặc nếu unique index chặn kích hoạt trùng.
- Kiểm tra user cụ thể tồn tại/đang hoạt động; role tồn tại; department tồn tại/đang hoạt động. Role hiện không có trường `isActive` trong schema Identity.
- Mọi bước phải có ít nhất một người duyệt phù hợp (`count > 0`). POST/PUT trả **400 và không lưu** nếu bất kỳ bước nào có `count = 0`, áp dụng cả `isActive=true` và `isActive=false`, cho cả User cụ thể và Role + Department. Validation chạy trước thao tác ghi nên không tạo phiên bản/bước mới hoặc tắt bản Active cũ khi bị từ chối.

Trả `200 OK` và definition đầy đủ sau cập nhật. Với lỗi validation, trả `400` kèm `errors` hoặc `detail`; form hiển thị nguyên nhân ngay tại form.

### Đếm người phù hợp

#### `GET /api/v1/workflow/count-assignees`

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

Backend trả dạng `{ "count": N }`. Đếm user đang hoạt động phù hợp với tiêu chí. Với người cụ thể, trả `1` nếu user tồn tại/đang hoạt động, nếu không thì `0`. Với vai trò + phòng ban, đếm user hoạt động có cả vai trò và phòng ban tương ứng, phòng ban phải đang hoạt động. Thiếu query bắt buộc, GUID sai hoặc kết hợp hai cách giao người trả `400`.

**Quy tắc Sprint 2 đã chốt:** Backend và TASK-44 cùng chặn lưu khi `count=0`. POST/PUT trả `400 ProblemDetails`, kể cả quy trình inactive. `detail` nêu số thứ tự và tên tất cả các bước không có người duyệt; `errors` dùng chỉ số mảng bắt đầu từ 0, ví dụ `steps[1].assignee`. Frontend hiện đọc `detail` hoặc các phần tử `errors`, không cần đổi request/response để hiển thị lỗi.

Ví dụ khi bước 2 không có người duyệt:

```json
{
  "status": 400,
  "detail": "Bước 2 ('Pháp chế'): không có người duyệt phù hợp (count = 0).",
  "errors": {
    "steps[1].assignee": ["Bước 2 ('Pháp chế'): không có người duyệt phù hợp (count = 0)."]
  }
}
```

API đếm người giữ nguyên hành vi, bao gồm trả `{ "count": 0 }` với `200` khi truy vấn hợp lệ nhưng không có người phù hợp. GET danh sách/chi tiết vẫn trả `warnings` khi nhân sự thay đổi sau lần lưu hợp lệ (ví dụ người duyệt bị khóa, chuyển phòng ban hoặc gỡ vai trò); GET không bị chặn bởi validation POST/PUT. Kiểm tra thiếu người tại lúc gửi duyệt (`422`) thuộc TASK-46/TASK-67.

### Quyền truy cập

- Menu cấu hình quy trình chỉ hiển thị cho role `ADMIN`.
- Toàn bộ endpoint cấu hình và đếm người yêu cầu đăng nhập (`401` nếu thiếu/sai token) cùng permission `workflow.configure` hoặc role `ADMIN` (`403` nếu thiếu quyền), kể cả thao tác đọc. `/info` giữ hành vi public hiện tại.
- Không dựa vào việc ẩn menu để bảo vệ API.

### Các điểm cần phối hợp TASK-44 sau review TASK-43

- Mã quy trình có giới hạn **50 ký tự**, khớp DTO, EF configuration và cột `varchar(50)`. Form tạo hiện dùng `maxLength={100}`; cần chỉnh về 50 ở TASK-44. Backend trả `400` nếu quá dài, không mở rộng schema để khớp giá trị 100.
- Chính sách `count=0` đã đồng bộ: giữ nguyên hành vi chặn lưu trên TASK-44; backend kiểm tra lại khi POST/PUT, kể cả khi số đếm trên UI đã cũ.
- Bổ sung `warnings: {stepOrder: number; detail: string}[]` vào kiểu response và hiển thị cảnh báo server; type hiện tại chưa khai báo trường này. Giao diện đếm người chỉ phản ánh thời điểm gọi API, nhân sự có thể thay đổi trước khi lưu.
- Khi nhận `409` do phiên bản mới/cập nhật đồng thời, cần cho tải lại danh sách trước lần sửa tiếp. Hiện form chỉ hiện lỗi; không có thao tác tải lại riêng.
- PUT trả ID/version mới: code hiện tại dùng `saved` để thay dòng cũ, gán lại `selectedDefinition` và `draft`, đã tương thích; không cần tự tăng version phía client.
- Source form hiện khóa `code`/`entityType` khi sửa; nhận định trước đây rằng còn cho nhập là không chính xác, không cần sửa hai trường này.

## TASK-51 / TASK-52 — Hồ sơ cần tôi xử lý

Backend TASK-51 đã triển khai `GET /api/v1/workflow/inbox`; chưa triển khai Frontend TASK-52. API xử lý duyệt TASK-53 được bổ sung tại mục cuối tài liệu này. Chi tiết inbox và cách chạy test xem [hướng dẫn TASK-51](./task51-workflow-inbox-api-guide.md).

### Quyền và dữ liệu được phép đọc

- Bắt buộc JWT hợp lệ. Backend lấy user ID từ `NameIdentifier`/`sub`, kiểm tra tài khoản tồn tại và đang hoạt động trong Identity.
- Không yêu cầu role ADMIN hay `workflow.configure`: quyền đọc dựa trên người **được giao đích danh**. ADMIN cũng chỉ thấy inbox của chính mình.
- Chỉ lấy step `Pending`, instance `Running`, `stepOrder == currentStepOrder`, và `assigneeUserId == người trong JWT`. Waiting, bước đã xử lý, workflow kết thúc và bước giao cho người khác đều bị loại trước khi đếm/phân trang.
- Không có `userId` trong DTO query. Nếu gửi query `userId` hoặc `assigneeUserId`, API trả 400; không có chế độ xem hộ inbox của người khác.

### Query `WorkflowInboxQuery`

| Trường | Kiểu | Mặc định | Quy tắc |
|---|---|---|---|
| `pageIndex` | integer | 1 | Bắt đầu từ 1; offset không vượt `int.MaxValue` |
| `pageSize` | integer | 20 | Từ 1 đến 100 |
| `entityType` | string, tùy chọn | Không lọc | Dùng `Contract`, `Addendum`, `PriceList`, `PaymentStatement`; giá trị không hợp lệ trả 400 |

Ví dụ: `GET /api/v1/workflow/inbox?pageIndex=1&pageSize=20&entityType=Contract`.

### Response `PagedResult<WorkflowInboxItemDto>`

Ví dụ JSON minh họa cấu trúc; các ID workflow/step và số liệu không phải response chụp từ database của nhóm:

```json
{
  "items": [
    {
      "stepInstanceId": "019b0000-5100-7000-8000-000000000001",
      "workflowInstanceId": "019b0000-5100-7000-8000-000000000002",
      "entityType": "Contract",
      "entityId": "019b0000-5100-7000-8000-000000000003",
      "stepOrder": 1,
      "stepName": "Quản lý Kinh doanh rà soát",
      "status": "Pending",
      "entityCode": "HD-2026-0001",
      "contractId": "019b0000-5100-7000-8000-000000000003",
      "contractCode": "HD-2026-0001",
      "customerId": "019318a0-0800-7000-8000-000000000800",
      "customerName": "Khách hàng ví dụ",
      "documentSummaryAvailable": true,
      "submittedByUserId": "019318a0-0400-7000-8000-000000000400",
      "submittedByUsername": "nv_kinhdoanh",
      "submittedByFullName": "Người gửi ví dụ",
      "submittedAt": "2026-12-03T08:00:00+00:00"
    }
  ],
  "pageIndex": 1,
  "pageSize": 20,
  "totalCount": 1,
  "totalPages": 1,
  "hasPreviousPage": false,
  "hasNextPage": false
}
```

- `totalCount` đếm toàn bộ **step** thỏa quyền/lọc, không chỉ số phần tử của trang. Sắp theo `submittedAt` giảm dần, rồi `stepInstanceId` tăng dần để ổn định khi ngày gửi bằng nhau.
- Contract: `entityCode` và `contractCode` là mã hợp đồng. Addendum: `entityCode` là mã phụ lục; `contractId`/`contractCode` là hợp đồng cha; khách hàng lấy từ hợp đồng cha.
- Người gửi lấy từ `WorkflowInstance.StartedByUserId` qua Identity, không suy từ owner hợp đồng. Ngày gửi là `WorkflowInstance.StartedAt`, không phải ngày tạo hợp đồng.
- `entityCode`, `contractId`, `contractCode`, `customerId`, `customerName`, `submittedByUsername`, `submittedByFullName` có thể null. `documentSummaryAvailable=false` khi chưa giải được dữ liệu hồ sơ. Không lấy metadata từ hồ sơ loại khác chỉ vì UUID trùng.
- Adapter hiện hỗ trợ tóm tắt Contract/Addendum. PriceList/PaymentStatement chưa có trong model migration thống nhất nên các bước được giao vẫn xuất hiện/lọc được, nhưng metadata hồ sơ để null và cờ false. TASK-52 cần fallback, không tự đoán đường dẫn từ `contractId=null`.
- Inbox rỗng hoặc trang vượt cuối trả 200 với `items=[]`; `totalCount` vẫn phản ánh điều kiện lọc. Chưa có hồ sơ thì tổng là 0.

### HTTP status và tích hợp TASK-52

| Status | Ý nghĩa |
|---|---|
| 200 | Trang kết quả, kể cả rỗng |
| 400 | Query phân trang/loại hồ sơ sai, offset vượt giới hạn hoặc truyền userId/assigneeUserId |
| 401 | JWT thiếu/sai/hết hạn hoặc subject không phải UUID khác rỗng |
| 403 | JWT còn hợp lệ nhưng tài khoản không tồn tại/đã khóa |

TASK-52 dùng JWT phiên hiện tại, không gửi userId. Đổi `entityType` thì đặt lại `pageIndex=1`. Lấy badge bằng `GET /inbox?pageIndex=1&pageSize=1` không lọc loại và dùng `totalCount`, không dùng `items.length`. Các nút xử lý duyệt tích hợp theo contract TASK-53 bên dưới, không thuộc API inbox TASK-51. Không có sửa Frontend trong lượt triển khai Backend.

## TASK-53 / TASK-56 — Xử lý duyệt

Chi tiết nghiệp vụ, transaction, migration và kiểm thử: [hướng dẫn TASK-53](./task53-workflow-decision-api-guide.md).

| Endpoint | Ý nghĩa |
|---|---|
| `POST /api/v1/workflow/{id}/approve` | Duyệt bước hiện tại; kích hoạt bước kế hoặc hoàn tất Approved |
| `POST /api/v1/workflow/{id}/reject` | Kết thúc Rejected, hủy các bước sau |
| `POST /api/v1/workflow/{id}/request-revision` | Kết thúc lần gửi với RevisionRequested, hủy các bước sau; cho phép sửa/gửi instance mới qua API nghiệp vụ |

`id` là workflowInstanceId từ inbox. Bắt buộc JWT và tài khoản hoạt động, đúng assignee của bước Pending/current trong instance Running. Không có ADMIN bypass hoặc actorId tùy ý từ client. Hiện hỗ trợ Contract/Addendum; PriceList/PaymentStatement trả 422 trước khi ghi vì chưa có adapter kết quả.

Request dùng chung:

```typescript
interface WorkflowDecisionRequest {
  stepInstanceId: string; // UUID bắt buộc, khác rỗng, thuộc instance trên route
  comment?: string | null; // <= 1000 ký tự; reject/revision bắt buộc không trắng
}
```

Trường JSON ngoài DTO bị từ chối 400. Ví dụ body: `{"stepInstanceId":"019b0000-5300-7000-8000-000000000002","comment":"Bổ sung hồ sơ đính kèm."}`. Đây là UUID minh họa, client dùng ID thật trong inbox. Backend trim comment, tự đặt actor và thời gian.

HTTP 200 trả object trực tiếp:

```typescript
interface WorkflowDecisionResultDto {
  workflowInstanceId: string;
  stepInstanceId: string; // bước vừa xử lý
  historyId: string;
  action: "Approve" | "Reject" | "RequestRevision";
  stepStatus: "Approved" | "Rejected" | "RevisionRequested";
  workflowStatus: "Running" | "Approved" | "Rejected" | "RevisionRequested";
  currentStepOrder: number | null;
  currentStepInstanceId: string | null;
  currentAssigneeUserId: string | null;
  actedAt: string; // DateTimeOffset ISO 8601
  completedAt: string | null;
  cancelledStepInstanceIds: string[];
}
```

Ba trường `current*` null khi workflow kết thúc; `completedAt` có giá trị. Reject/RequestRevision có thể trả danh sách các bước sau đã chuyển `Cancelled`, đồng thời ghi history `Cancel`. `OnReject` trong cấu hình không đổi ý nghĩa ba endpoint này. TASK-56 cần hiển thị Cancelled trong timeline.

| Status | Xử lý |
|---|---|
| 400 | Thiếu/sai stepInstanceId, JSON thừa trường, comment quá dài hoặc thiếu lý do reject/revision |
| 401 | Thiếu/sai JWT hoặc subject UUID không hợp lệ |
| 403 | Không phải assignee, tài khoản bị khóa/không tồn tại |
| 404 | Không có instance hoặc step không thuộc instance |
| 409 | Đã xử lý/chưa tới lượt/workflow kết thúc, cấu trúc sai hoặc xung đột concurrency/constraint |
| 422 | Không tìm được người bước kế hoặc chưa có adapter loại hồ sơ; không tiêu thụ bước hiện tại |

Sau 200, tải lại inbox/badge/timeline/trạng thái hồ sơ. Sau 403/409, tải lại trước khi cho thao tác tiếp. Không tự retry với step mới: cùng người được giao hai bước vẫn phải quyết định riêng từng stepInstanceId. Gửi lại cùng bước đã xử lý trả 409. Backend tái sử dụng TASK-67 và version đã chốt, đồng bộ Contract/Addendum qua TASK-54 trong transaction PostgreSQL; frontend không tự chọn người hay cập nhật trạng thái.
