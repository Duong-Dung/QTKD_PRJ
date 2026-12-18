# Hướng dẫn bàn giao TASK-51 — API hồ sơ cần tôi xử lý

> **Sprint:** 02 · **PBI:** PB-15 · **Người thực hiện:** Huy  
> **Nhánh:** `feature/huy-task-46-51-53` · **Cập nhật:** 03/12/2026  
> **Người tích hợp tiếp:** Hảo — TASK-52.

## 1. Chức năng và phạm vi

TASK-51 cung cấp **GET `/api/v1/workflow/inbox`** để người đăng nhập xem các bước đang được giao cho chính mình, có phân trang, lọc loại hồ sơ và thông tin tóm tắt.

API tận dụng `WorkflowInstance`/`WorkflowStepInstance` đã được TASK-46 tạo, với người được giao do TASK-67 chọn. TASK-51 không tạo lại workflow, không chọn lại người, không đổi trạng thái và không thực hiện approve/reject. TASK-52 (giao diện) và TASK-53 (xử lý duyệt) chưa được thực hiện trong lượt này.

Tài liệu liên quan:

- [Contract tích hợp TASK-51/TASK-52](./task38-44-ui-api-contract.md#task-51--task-52--hồ-sơ-cần-tôi-xử-lý).
- [TASK-46 — Gửi duyệt chống trùng](./task46-workflow-submission-api-guide.md).
- [TASK-43 — Cấu hình quy trình](./task43-workflow-configuration-api-guide.md).
- [TASK-41 — Schema/migration](./task41.md), [TASK-42 — Seed](./task42.md).

## 2. Quyền truy cập và cách lọc inbox

```http
GET /api/v1/workflow/inbox
Authorization: Bearer <access_token>
```

Endpoint có `[Authorize]`. Backend lấy ID từ JWT `ClaimTypes.NameIdentifier` hoặc `sub`, kiểm tra GUID khác rỗng, rồi tra Identity để xác nhận user còn tồn tại và đang hoạt động. Không có fallback sang tài khoản mẫu nếu token thiếu ID.

Một dòng được trả về khi đáp ứng **đồng thời**:

1. `WorkflowStepInstance.AssigneeUserId` bằng user trong JWT.
2. Step có `Status=Pending`.
3. Workflow instance có `Status=Running`.
4. `StepOrder` bằng `CurrentStepOrder` của instance.
5. Loại hồ sơ khớp bộ lọc nếu client gửi `entityType`.

Điều kiện được áp dụng trong SQL **trước Count/Skip/Take**. Không tải toàn bộ inbox rồi lọc user ở client hoặc trong bộ nhớ.

Không yêu cầu role ADMIN hay permission `workflow.configure`; chính việc được giao bước là quyền đọc trong endpoint này. Nhân viên/manager/director có JWT hợp lệ và tài khoản hoạt động đều có thể xem phần được giao. **ADMIN không có quyền xem hộ** trong API này.

Client không được gửi `userId` hoặc `assigneeUserId`; nếu gửi hai query này, API trả 400. Việc ẩn/hiện menu không thay cho kiểm tra quyền ở backend. Khi phát triển TASK-53, vẫn phải kiểm tra lại người được giao và trạng thái hiện tại ở thời điểm thao tác; một dòng từng xuất hiện trong inbox không phải quyền duyệt vĩnh viễn.

## 3. Request DTO

`WorkflowInboxQuery`:

| Trường | Kiểu | Mặc định | Kiểm tra |
|---|---|---|---|
| `pageIndex` | integer | 1 | Từ 1; offset tính bằng số 64-bit và phải không quá `int.MaxValue` |
| `pageSize` | integer | 20 | Từ 1 đến 100 |
| `entityType` | string hoặc bỏ qua | Không lọc | Dùng tên chuẩn `Contract`, `Addendum`, `PriceList`, `PaymentStatement` |

Ví dụ:

```http
GET /api/v1/workflow/inbox?pageIndex=1&pageSize=20&entityType=Contract
```

Parser hiện dùng chung với Workflow: tên chuẩn không phân biệt hoa thường và còn chấp nhận các alias đã có như `contracts`, `addenda`. TASK-52 nên gửi tên chuẩn để contract rõ ràng. Bỏ `entityType` để lấy tất cả loại; giá trị không hỗ trợ trả 400.

Sắp xếp cố định: **ngày gửi giảm dần**, sau đó **ID step tăng dần**. Quy tắc thứ hai tránh trùng/lọt dòng giữa các trang khi ngày gửi bằng nhau. Chưa có tham số sort, search, lọc người gửi hoặc xem inbox của user khác.

## 4. Response DTO cho Hảo

API trả `PagedResult<WorkflowInboxItemDto>` theo quy ước chung của repo, không trả mảng trần:

```typescript
export interface WorkflowInboxItemDto {
  stepInstanceId: string;
  workflowInstanceId: string;
  entityType: "Contract" | "Addendum" | "PriceList" | "PaymentStatement";
  entityId: string;
  stepOrder: number;
  stepName: string;
  status: "Pending";
  entityCode: string | null;
  contractId: string | null;
  contractCode: string | null;
  customerId: string | null;
  customerName: string | null;
  documentSummaryAvailable: boolean;
  submittedByUserId: string;
  submittedByUsername: string | null;
  submittedByFullName: string | null;
  submittedAt: string;
}

export interface WorkflowInboxResponse {
  items: WorkflowInboxItemDto[];
  pageIndex: number;
  pageSize: number;
  totalCount: number;
  totalPages: number;
  hasPreviousPage: boolean;
  hasNextPage: boolean;
}
```

Đây là kiểu mô tả để tích hợp, **chưa được thêm vào Frontend**. Backend DTO nằm ở `WorkflowInboxDtos.cs`.

### 4.1. Ý nghĩa các trường

| Nhóm | Lấy từ đâu / dùng thế nào |
|---|---|
| `stepInstanceId` | ID bước cụ thể đang chờ; dùng làm key của dòng; giữ để tích hợp thao tác TASK-53 sau này |
| `workflowInstanceId` | ID lần chạy Workflow, không phải ID definition |
| `entityType`, `entityId` | Xác định hồ sơ đang được duyệt; với Addendum thì entityId là ID phụ lục |
| `stepOrder`, `stepName` | Thứ tự và tên bước của version definition mà step instance đang tham chiếu |
| `entityCode` | Contract: mã hợp đồng; Addendum: mã phụ lục |
| `contractId`, `contractCode` | Contract: chính hợp đồng đó; Addendum: hợp đồng cha |
| `customerId`, `customerName` | Khách hàng của hợp đồng hoặc của hợp đồng cha phụ lục |
| `submittedBy*` | Người gửi thật theo `WorkflowInstance.StartedByUserId`, tra Identity; không lấy owner hợp đồng để thay thế |
| `submittedAt` | `WorkflowInstance.StartedAt`, là ngày gửi, không phải ngày tạo hợp đồng hoặc ngày phân công bước |
| `documentSummaryAvailable` | Có giải được thông tin hồ sơ hay không; không phải trạng thái phê duyệt |
| `totalCount` | Số step hợp lệ trên **tất cả trang** sau lọc loại và quyền; không phải `items.length` |

Ngày được trả theo ISO 8601 có múi giờ; TASK-52 định dạng theo giờ Việt Nam khi hiển thị. Không dùng ngày bắt đầu hiệu lực hợp đồng làm ngày gửi.

### 4.2. Metadata thiếu hoặc chưa hỗ trợ

Adapter hiện giải được dữ liệu **Contract và Addendum** trong model migration thống nhất. Với hồ sơ không tìm thấy, hoặc PriceList/PaymentStatement chưa được tích hợp vào adapter này:

- Dòng step được giao vẫn xuất hiện, tổng số bản ghi không bị giảm giả.
- `documentSummaryAvailable=false`; các trường metadata hồ sơ để null.
- ID workflow/step/entity và người gửi/ngày gửi vẫn có giá trị theo dữ liệu Workflow.
- Không tìm một Contract có cùng UUID để đoán metadata cho loại khác.

Khách hàng hoặc người gửi không tìm thấy thì tên có thể null; không trả dữ liệu của người/hồ sơ khác để lấp chỗ trống. Người gửi đã bị khóa vẫn có thể được tra tên lịch sử nếu còn bản ghi; chỉ **người đang gọi inbox** phải active.

PriceList/PaymentStatement đã có entity trong module riêng, nhưng chưa có nguồn đọc được nối vào adapter/model migration thống nhất này. Không coi TASK-51 đã hoàn thành tóm tắt nghiệp vụ cho hai loại đó; cần mở rộng adapter cùng chủ sở hữu module khi triển khai.

## 5. Ví dụ response

JSON sau minh họa một phụ lục, các ID/số liệu ví dụ không phải dữ liệu chụp từ database của nhóm:

```json
{
  "items": [
    {
      "stepInstanceId": "019b0000-5100-7000-8000-000000000001",
      "workflowInstanceId": "019b0000-5100-7000-8000-000000000002",
      "entityType": "Addendum",
      "entityId": "019b0000-5100-7000-8000-000000000003",
      "stepOrder": 1,
      "stepName": "Quản lý Kinh doanh duyệt phụ lục",
      "status": "Pending",
      "entityCode": "PL-HD-2026-0001-01",
      "contractId": "019b0000-5100-7000-8000-000000000004",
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

Inbox chưa có việc trả **200**, `items=[]`, `totalCount=0`, `totalPages=0`. Nếu chỉ số trang vượt cuối, vẫn 200 và `items=[]`, còn totalCount giữ tổng thực tế sau lọc. `hasPreviousPage`/`hasNextPage` theo `PagedResult` dùng chung.

## 6. Xử lý lỗi

| Status | Nguyên nhân | TASK-52 xử lý |
|---|---|---|
| 400 | pageIndex/pageSize sai, offset quá lớn, entityType sai, client truyền userId/assigneeUserId | Hiện lỗi `detail`/`errors`; sửa query |
| 401 | Token thiếu, sai, hết hạn hoặc subject không phải GUID khác rỗng | Dùng luồng làm mới phiên/đăng nhập của `api.ts` |
| 403 | Token còn hợp lệ nhưng tài khoản đã khóa hoặc không tồn tại | Hiện lỗi quyền/tài khoản, không giả hiển thị inbox rỗng |
| 200 rỗng | Người gọi hợp lệ nhưng không có step được giao ở trang/lọc đang chọn | Hiện trạng thái rỗng, không coi là lỗi quyền |

Ví dụ phần lỗi nghiệp vụ khi giả mạo query:

```json
{
  "status": 400,
  "detail": "Inbox chỉ dùng người đăng nhập từ JWT; không nhận userId/assigneeUserId từ client.",
  "errors": {
    "userId": ["Inbox chỉ dùng người đăng nhập từ JWT; không nhận userId/assigneeUserId từ client."]
  }
}
```

Lỗi thực tế có thể có thêm `title`, `type`, `instance`, `traceId`, `timestamp`. Lỗi model binding/DataAnnotations có thể chỉ có `errors`; lỗi 401 của middleware không bảo đảm body ProblemDetails. `readError()` hiện có trong frontend đã có cơ chế fallback theo status.

## 7. Cách tích hợp TASK-52

1. Bổ sung type ở Frontend theo mục 4 và hàm gọi API bằng phiên JWT hiện tại. Không gửi ID user lấy từ form/localStorage.
2. Gửi `pageIndex`, `pageSize`, tùy chọn `entityType`; đổi bộ lọc thì đặt lại trang 1.
3. Hiển thị mã hồ sơ/mã hợp đồng, khách hàng, người gửi, ngày gửi và bước. Với Addendum, phân biệt mã phụ lục với mã hợp đồng cha.
4. Dùng `stepInstanceId` làm key của dòng. Chọn trang chi tiết theo entityType/entityId; không tự mở một đường dẫn Contract với entityId của Addendum.
5. Nếu metadata null/cờ false, hiển thị fallback như loại hồ sơ + ID và thông báo chưa có dữ liệu; không tạo link từ contractId null.
6. Badge tổng việc chờ: gọi `GET /api/v1/workflow/inbox?pageIndex=1&pageSize=1` **không lọc loại** và dùng totalCount. Khi đang lọc loại, totalCount chỉ là tổng của loại đó.
7. Tải lại danh sách/badge khi trở lại trang hoặc sau khi thao tác xử lý đã thành công ở TASK-53 sau này. Chưa có push notification/polling tự động trong TASK-51.
8. Không giới hạn menu chỉ cho ADMIN. API đọc theo assignee, không theo quyền quản trị cấu hình. Không hiển thị nút approve/reject như thể đã có API từ TASK-51.

Không có sửa Frontend trong lượt này; đây là checklist phối hợp cho Hảo.

## 8. Kiến trúc và số query

| File | Trách nhiệm |
|---|---|
| [WorkflowController.cs](../../src/Modules/Workflow/Controllers/WorkflowController.cs) | Route inbox, Authorize, lấy actor từ JWT, chặn query userId |
| [WorkflowInboxDtos.cs](../../src/Modules/Workflow/DTOs/WorkflowInboxDtos.cs) | DTO request/response |
| [WorkflowInboxService.cs](../../src/Modules/Workflow/Services/WorkflowInboxService.cs) | Lọc/count/page, kiểm tra user active, ghép dữ liệu theo lô |
| [WorkflowDocumentSummaries.cs](../../src/BuildingBlocks/Workflow/WorkflowDocumentSummaries.cs) | Contract adapter đọc tóm tắt liên module |
| [WorkflowDocumentSummaryLookup.cs](../../src/Api/Persistence/WorkflowDocumentSummaryLookup.cs) | Đọc Contract/Addendum/Customer bằng QtkdDbContext thống nhất |
| [PersistenceExtensions.cs](../../src/Api/Extensions/PersistenceExtensions.cs) | Đăng ký adapter ở composition root API |
| [WorkflowModuleExtensions.cs](../../src/Modules/Workflow/Extensions/WorkflowModuleExtensions.cs) | Đăng ký inbox service |

Không thêm project reference Workflow → Contracts/Customers hoặc thêm entity nghiệp vụ vào WorkflowDbContext. Chỉ adapter ở API biết model thống nhất.

Một trang có dữ liệu thực hiện tối đa:

1. Một query Identity kiểm tra người gọi đang hoạt động.
2. Một query Count theo quyền/lọc.
3. Một query lấy trang và tên step definition.
4. Tối đa hai query tóm tắt: Contract + Customer, Addendum + Contract cha + Customer; chỉ truy vấn loại xuất hiện trên trang.
5. Một query Identity theo tập ID người gửi trên trang.

Tổng tối đa **6 query**, không gọi dịch vụ lấy chi tiết cho từng dòng. Trang rỗng/vượt cuối bỏ qua enrichment. Lookup chỉ nhận các reference đã được phân quyền và phân trang; không nhận toàn bộ danh sách hồ sơ của hệ thống.

Kết quả đọc tên/mã/khách hàng là dữ liệu **hiện tại** từ module nghiệp vụ, không phải snapshot lúc Submit. Count và trang được đọc bằng hai query, metadata ở DbContext khác; nếu có người xử lý đồng thời, tổng và trang có thể lệch tạm thời. Client cần hỗ trợ tải lại; TASK-53 vẫn kiểm tra trạng thái tại lúc thao tác.

## 9. Chạy và kiểm thử

### 9.1. Chạy API

Theo [README](../../README.md), cần .NET 10 và PostgreSQL. Chạy từ gốc repo:

```powershell
docker compose up -d postgres
dotnet restore QtkdSolution.sln
dotnet run --project src/Api/Qtkd.Api.csproj --launch-profile http
```

API local ở `http://localhost:5210`, Swagger `/swagger`. Nếu dùng PostgreSQL cài sẵn, bỏ lệnh Docker và cấu hình `ConnectionStrings__DefaultConnection` theo máy. Dùng token của người được giao bước; không dùng tài khoản ADMIN để kỳ vọng thấy toàn bộ việc của manager.

Có thể gửi một hợp đồng hợp lệ qua endpoint TASK-47/TASK-46 hiện có, xác định người được TASK-67 giao bước đầu rồi đăng nhập người đó để gọi inbox. Các bước Waiting chưa tới lượt sẽ không xuất hiện. TASK-51 không cung cấp API giả lập duyệt/chuyển bước.

### 9.2. Lệnh test

```powershell
dotnet build --no-restore
dotnet test --no-restore --filter 'FullyQualifiedName~WorkflowInbox'
```

Test PostgreSQL dùng fixture chung với TASK-43/TASK-46. Server test phải đang chạy, user có quyền CREATE DATABASE; thay các giá trị dưới đây:

```powershell
$env:TASK43_POSTGRES_CONNECTION = 'Host=127.0.0.1;Port=5432;Database=postgres;Username=postgres;Password=<mat_khau_test>'
dotnet test --no-restore --filter 'FullyQualifiedName~WorkflowInboxPostgresTests'
dotnet test --no-restore
```

Tên biến giữ nguyên vì dùng chung fixture. Fixture tạo database ngẫu nhiên `qtkd_task43_test_<UUID>`, migrate/seed rồi tự dọn database đó. Không đặt biến thì test PostgreSQL skip rõ ràng, không chuyển sang InMemory. Migration hiện tại không thay đổi trong TASK-51.

### 9.3. Kết quả ngày 03/12/2026

| Nhóm | File | Kết quả |
|---|---|---|
| Unit/InMemory | [WorkflowInboxUnitTests.cs](../../tests/UnitTests/WorkflowInboxUnitTests.cs) | **13/13 đạt** |
| HTTP + InMemory | [WorkflowInboxApiTests.cs](../../tests/IntegrationTests/WorkflowInboxApiTests.cs) | **18/18 đạt** |
| PostgreSQL thật | [WorkflowInboxPostgresTests.cs](../../tests/IntegrationTests/WorkflowInboxPostgresTests.cs) | **6/6 đạt** |
| Toàn solution, gồm các nhóm trên | 271 unit + 136 integration | **407/407 đạt**, không skip khi bật PostgreSQL |
| Build `dotnet build --no-restore` | .NET 10 | **0 lỗi, 0 cảnh báo** |

PostgreSQL thật được dùng là **18.6 trên Windows**, cụm riêng cổng 55443; chưa chạy lại PostgreSQL 16 trong Docker. Toàn suite gồm 23 test PostgreSQL thật: 10 TASK-43, 7 TASK-46, 6 TASK-51. Database test đã được dọn và cụm PostgreSQL riêng đã dừng sau kiểm thử.

Sáu test PostgreSQL TASK-51 kiểm chứng:

1. SQL chỉ trả step đúng assignee/Pending/Running/current order; thông tin Contract/Addendum/Customer/Identity chính xác; Admin không vượt quyền.
2. Lọc loại và tổng sau lọc, phân trang ổn định khi ngày gửi bằng nhau, trang vượt cuối.
3. Đo số câu SQL bằng DbCommandInterceptor: tăng từ trang 1 dòng lên 20 dòng vẫn tối đa 6 query, không N+1.
4. Metadata thiếu và UUID trùng giữa các loại không làm lấy nhầm dữ liệu Contract.
5. JWT thiếu trả 401; giả userId/loại sai/trang sai trả 400; user khóa/không tồn tại trả 403.
6. Inbox đọc đúng instance/assignee được **TASK-46/TASK-67 thực sự tạo**, không chỉ dữ liệu fixture thủ công.

Unit test cũng kiểm tra lookup batch chỉ nhận reference của trang được trả. HTTP/InMemory bổ sung token sai/hết hạn, subject sai/rỗng, cùng role nhưng khác người, không có việc và mọi điều kiện query lỗi.

## 10. Việc cần phối hợp tiếp

- Hảo triển khai TASK-52 theo DTO/contract này, đặc biệt totalCount cho badge và fallback nullable.
- Chủ sở hữu Pricing/Payments bổ sung adapter tóm tắt khi hai loại hồ sơ có nguồn đọc phù hợp; giữ bộ khóa `(entityType, entityId)` để tránh lẫn dữ liệu.
- TASK-53 phải kiểm tra lại assignee/Pending/Running/current order ở server khi duyệt. Inbox GET chỉ là danh sách tại thời điểm đọc.
- Không mở rộng inbox thành API xem việc người khác bằng userId, kể cả cho Admin, nếu chưa có yêu cầu/quyền riêng và kiểm thử mới.
- Các index TASK-41 cho `assignee_user_id, status`, instance FK và Running tiếp tục được giữ; chưa có migration mới. Theo dõi kế hoạch truy vấn nếu dữ liệu tăng lớn, không suy từ số query cố định thành cam kết thời gian đáp ứng.

TASK-51 không sửa Frontend, service gửi duyệt TASK-46 hoặc resolver TASK-67, không triển khai giao diện hay thao tác duyệt.
