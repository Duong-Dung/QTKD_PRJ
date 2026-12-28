# TASK-112 — Giải thích kỹ thuật Kiểm thử Audit Trail (`PB-32`)

## 1. Mục tiêu của TASK-112
Sau khi hoàn thành cơ chế ghi snapshot bất biến (`TASK-110`) và API / giao diện Nhật ký hệ thống (`TASK-111`), **TASK-112** xây dựng bộ kiểm thử tự động (Unit Test + Integration Test) để chứng minh:
- Mọi thao tác nghiệp vụ quan trọng (`Contract`, `PriceList`/`PriceItem`, `PaymentStatement`/`PaymentLine`, gán kế toán `AssignAccountant`) đều sinh bản ghi audit đúng `Actor`, `Action`, `CorrelationId`, `BeforeJson`/`AfterJson`.
- Dữ liệu audit đảm bảo **tính bất biến (append-only)**: snapshot cũ giữ nguyên sau khi dữ liệu hiện tại bị sửa/duyệt nhiều lần; mọi thao tác `UPDATE`/`DELETE` bị chặn ở cả tầng ORM (`AuditDbContext`) và tầng DB (trigger PostgreSQL `trg_audit_logs_immutable`).
- **Bộ lọc & phân trang** hoạt động chính xác (lọc theo `entityType`, `entityId`, `action`, `actor`, khoảng ngày theo **UTC+7**).
- **Phân quyền chặt chẽ**: chỉ tài khoản **`ADMIN`** được gọi `GET /api/v1/audit/logs` (`200 OK`); tài khoản `STAFF`, `MANAGER`, `DIRECTOR` đều nhận **`403 Forbidden`**; chưa đăng nhập nhận **`401 Unauthorized`**.

---

## 2. Thay đổi hỗ trợ kiểm thử (không ảnh hưởng runtime)
Để unit test trực tiếp logic dựng snapshot trong `AuditSaveChangesInterceptor` mà không làm thay đổi DI hay hành vi production:
- [Qtkd.BuildingBlocks.csproj](../../src/BuildingBlocks/Qtkd.BuildingBlocks.csproj): thêm `<InternalsVisibleTo Include="Qtkd.UnitTests" />`.
- [AuditSaveChangesInterceptor.cs](../../src/BuildingBlocks/Auditing/AuditSaveChangesInterceptor.cs): tách logic tạo danh sách `PendingAuditEntry` sang hàm `internal BuildPendingEntries(DbContext context)`. Hàm `CapturePendingEntries` gọi lại trực tiếp hàm này nên hành vi runtime giữ nguyên 100%.

---

## 3. Chi tiết bộ Unit Tests
File: [AuditTrailTask112UnitTests.cs](../../tests/UnitTests/AuditTrailTask112UnitTests.cs) (`7 test`)

| Tên test | Nội dung kiểm chứng |
| :--- | :--- |
| `AuditDbContext_Insert_SucceedsAndStoresSnapshots` | Thêm mới `AuditLog` vào `AuditDbContext` lưu đúng `EntityType`, `EntityId`, `Action`, `Actor`, `AfterJson` |
| `AuditDbContext_UpdateExistingAuditLog_ThrowsAppendOnlyException` | Chỉnh sửa `AuditLog` đã tồn tại bị chặn ở cả `SaveChanges()` lẫn `SaveChangesAsync()` (`InvalidOperationException`) |
| `AuditDbContext_DeleteExistingAuditLog_ThrowsAppendOnlyException` | Xóa `AuditLog` đã tồn tại bị chặn (`InvalidOperationException` chứa `"append-only"`) |
| `Interceptor_CapturesContractLifecycle_WithExactActorActionAndSnapshots` | Kiểm tra đầy đủ vòng đời `Contract`: `Create` → `Update` → `Approve` → `Reject` → `Transition` → `Delete`; xác nhận snapshot cũ giữ nguyên giá trị gốc sau nhiều lần thay đổi |
| `Interceptor_CapturesPriceListAndPaymentStatement_AndIgnoresUnchangedAndNonAuditedEntities` | Kiểm tra ghi nhận `PriceList`, `PriceItem`, `PaymentStatement`, `PaymentLine`; bỏ qua update chỉ đổi `RowVersion`; bỏ qua entity không theo dõi (`Customer`) |
| `Interceptor_WithoutHttpContext_FallsBackToSystemActor` | Khi chạy ngoài HTTP request (job nền), `Actor` mặc định là `"system"` và `CorrelationId` là `null` |
| `AuditController_GetByEntityAndGetLogs_FilterCorrectly_IncludingUtcPlus7Dates` | Kiểm tra `GetByEntity` không phân biệt hoa/thường `entityType`, sắp xếp mới nhất trước; lọc `fromDate`/`toDate` đúng ranh giới ngày UTC+7; lọc kết hợp `entityType` + `actor` |

---

## 4. Chi tiết bộ Integration Tests

### 4.1. API Tests (chạy mặc định với InMemory, không cần DB ngoài)
File: [AuditTrailTask112ApiTests.cs](../../tests/IntegrationTests/AuditTrailTask112ApiTests.cs) (`8 test`)

| Tên test | Nội dung kiểm chứng |
| :--- | :--- |
| `GetLogs_Unauthenticated_Returns401Unauthorized` | Gọi `GET /api/v1/audit/logs` không có JWT trả `401` |
| `GetLogs_NonAdminRoles_Return403Forbidden` *(3 case: `STAFF`, `MANAGER`, `DIRECTOR`)* | Tài khoản không phải `ADMIN` đều nhận `403 Forbidden` |
| `GetLogs_AdminRole_FiltersAndPaginatesAccurately` | Tài khoản `ADMIN` tra cứu được (`200`), phân trang đúng (`pageIndex`, `pageSize`, `TotalCount`), lọc đúng theo `entityId`, `action`, `actor`, `fromDate`/`toDate` |
| `GetByEntity_Unauthenticated_Returns401Unauthorized` | Gọi `GET /api/v1/audit/entity/Contract/{id}` không có JWT trả `401` |
| `GetByEntity_AuthenticatedUser_ReturnsImmutableHistoricalSnapshots` | Người dùng đã đăng nhập xem được lịch sử hợp đồng sắp xếp mới → cũ; snapshot `Create` giữ nguyên giá trị ban đầu dù đã có `Update` và `Approve` sau đó |
| `AssignAccountant_ViaServiceWithEfStore_RecordsImmutableAuditLog` | Gọi `ContractAccountantService.AssignAsync` với `EfContractAccountantStore` thật sinh bản ghi `AssignAccountant` đúng `CorrelationId`, `BeforeJson` (`null`), `AfterJson` (`paymentOwnerUserId`) |

> **Lưu ý kỹ thuật khi viết test:** Trong `AssignAccountant_ViaServiceWithEfStore_RecordsImmutableAuditLog`, test dùng 3 `DbContext` InMemory cô lập (`ContractsDbContext`, `IdentityDbContext`, `AuditDbContext`) thay vì dùng chung `QtkdWebApplicationFactory` để tránh lỗi xung đột metadata `UserRole` của EF Core InMemory khi nhiều context chia sẻ cùng service provider.

### 4.2. PostgreSQL Tests (opt-in chạy với DB thật)
File: [AuditTrailTask112PostgresTests.cs](../../tests/IntegrationTests/AuditTrailTask112PostgresTests.cs) (`1 test`)

- Tạo database tạm cô lập trên PostgreSQL, tự chạy toàn bộ migration và seed.
- Thực hiện `Contract` (`Create` → `Update` → `Approve`), `PriceList` (`Create`), `PaymentStatement` (`Create`).
- Xác nhận interceptor ghi đúng snapshot JSONB vào `audit.audit_logs` và các snapshot cũ không bị ghi đè.
- Chạy SQL trực tiếp `UPDATE audit.audit_logs ...` và `DELETE FROM audit.audit_logs ...`, xác nhận cả hai đều bị trigger `trg_audit_logs_immutable` ném `PostgresException`.

---

## 5. Danh sách file đã tạo / chỉnh sửa
| File | Thay đổi |
| :--- | :--- |
| [Qtkd.BuildingBlocks.csproj](../../src/BuildingBlocks/Qtkd.BuildingBlocks.csproj) | Thêm `InternalsVisibleTo` cho `Qtkd.UnitTests` |
| [AuditSaveChangesInterceptor.cs](../../src/BuildingBlocks/Auditing/AuditSaveChangesInterceptor.cs) | Tách hàm `internal BuildPendingEntries` phục vụ unit test |
| [AuditTrailTask112UnitTests.cs](../../tests/UnitTests/AuditTrailTask112UnitTests.cs) | 7 unit tests cho `AuditDbContext`, `AuditSaveChangesInterceptor`, `AuditController` |
| [AuditTrailTask112ApiTests.cs](../../tests/IntegrationTests/AuditTrailTask112ApiTests.cs) | 8 integration tests cho phân quyền, lọc, phân trang, bất biến và `AssignAccountant` |
| [AuditTrailTask112PostgresTests.cs](../../tests/IntegrationTests/AuditTrailTask112PostgresTests.cs) | 1 test opt-in trên PostgreSQL thật kiểm tra JSONB snapshot và trigger bất biến |

---

## 6. Kết quả chạy test thực tế
- **UnitTests** (`--filter "Task=112"`): **`Passed: 7, Failed: 0, Skipped: 0`** (thời gian ~2s)
- **IntegrationTests** (`--filter "Task=112"`): **`Passed: 8, Failed: 0, Skipped: 1`** *(1 test bỏ qua là test PostgreSQL thật opt-in chưa truyền biến `TASK112_POSTGRES_CONNECTION`)*

### Lệnh chạy lại
```powershell
dotnet test tests/UnitTests/Qtkd.UnitTests.csproj --filter "Task=112"
dotnet test tests/IntegrationTests/Qtkd.IntegrationTests.csproj --filter "Task=112"

# Chạy kèm test PostgreSQL thật (trigger bất biến):
$env:TASK112_POSTGRES_CONNECTION = "Host=localhost;Port=5432;Username=postgres;Password=<mat-khau>"
dotnet test tests/IntegrationTests/Qtkd.IntegrationTests.csproj --filter "Task=112"
```
