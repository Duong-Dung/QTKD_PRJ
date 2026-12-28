# TASK-113 — Giải thích kỹ thuật Kiểm tra nhất quán dữ liệu và tối ưu Index (`PB-39`)

## 1. Mục tiêu của TASK-113
Đảm bảo dữ liệu nghiệp vụ cốt lõi luôn nhất quán (không chồng hiệu lực bảng giá/kỳ thanh toán, không âm đơn giá snapshot, không trùng bảng thanh toán gốc hoạt động) và bổ sung các composite index còn thiếu để tăng tốc các truy vấn danh sách/lọc chính trên PostgreSQL.

---

## 2. Rà soát & bổ sung Index

| Bảng | Index | Trạng thái | Mục đích tối ưu |
| :--- | :--- | :--- | :--- |
| `public.workflow_step_instances` | `ix_workflow_step_instances_assignee_user_id_status` | Đã có sẵn | Hộp thư duyệt theo người xử lý & trạng thái |
| `audit.audit_logs` | `ix_audit_logs_entity_type_entity_id_timestamp` | Đã có từ TASK-110 | Tra cứu lịch sử thay đổi theo đối tượng & thời gian |
| `production.billing_periods` | `ix_billing_periods_contract_id_from_date_to_date` | Đã có sẵn | Kiểm tra kỳ thanh toán theo hợp đồng & khoảng ngày |
| `public.contracts` | `ix_contracts_status_effective_dates` | **Mới (TASK-113)** | Lọc hợp đồng & job chuyển trạng thái `Approved → Active → Expired` |
| `public.contracts` | `ix_contracts_status_created_at` | **Mới (TASK-113)** | Danh sách hợp đồng lọc trạng thái, sắp xếp theo thời gian tạo |
| `public.price_lists` | `ix_price_lists_contract_service_status_dates` | **Mới (TASK-113)** | Tra cứu bảng giá `Effective` theo hợp đồng, nhóm dịch vụ & khoảng hiệu lực |
| `payments.payment_statements` | `ix_payment_statements_status_created_at` | **Mới (TASK-113)** | Danh sách bảng thanh toán trên workspace theo trạng thái |
| `payments.payment_statements` | `ix_payment_statements_contract_id_created_at` | **Mới (TASK-113)** | Lịch sử bảng thanh toán của từng hợp đồng (gồm cả bản `Cancelled`) |

Các migration đều dùng `CREATE INDEX IF NOT EXISTS` nên **idempotent** (chạy lại an toàn trên cả DB mới lẫn DB đã có sẵn index).

---

## 3. Lỗi thực tế phát hiện & đã sửa khi chạy test
Khi chạy `DataConsistencyTask113Tests` với `QtkdWebApplicationFactory` (EF Core InMemory), phát hiện `db.Database.IsRelational()` trong `AuditSaveChangesInterceptor` vẫn trả `true` do DI còn giữ extension Relational của Npgsql, khiến `GetDbConnection()` ném `InvalidOperationException`.

**Cách sửa** trong [AuditSaveChangesInterceptor.cs](../../src/BuildingBlocks/Auditing/AuditSaveChangesInterceptor.cs):
- Bổ sung hàm `IsSupportedRelationalProvider(DbContext db)` kiểm tra `ProviderName` không chứa `"InMemory"` trước khi mở connection/chạy lệnh SQL ghi `audit.audit_logs`.

---

## 4. Script SQL kiểm tra nhất quán dữ liệu
File: [check-data-consistency.sql](../../scripts/check-data-consistency.sql)

Script gồm **1 bảng tổng hợp nhanh** (`violation_count`) và **4 truy vấn chi tiết** (chỉ trả dòng khi có lỗi):
1. **`CHECK_01`**: Không có 2 bảng giá `Effective` chồng thời gian cho cùng `(contract_id, lower(service_category))`.
2. **`CHECK_02`**: Không có 2 kỳ thanh toán chồng thời gian trên cùng `contract_id`.
3. **`CHECK_03`**: 100% `payments.payment_lines` có snapshot `unit_price IS NOT NULL AND unit_price >= 0`.
4. **`CHECK_04`**: Không có 2 bảng thanh toán gốc hoạt động (`is_adjustment = FALSE AND status <> 'Cancelled'`) cho cùng `(contract_id, period_id)`.

### Cách chạy
- Trong **pgAdmin / DBeaver**: mở `scripts/check-data-consistency.sql` và bấm **Execute (F5)**. Kết quả sạch khi cả 4 dòng tổng hợp đều có `violation_count = 0`.
- Hoặc bằng `psql`:
  ```powershell
  psql "postgresql://postgres:<mat-khau>@localhost:5432/<ten-db>" -f scripts/check-data-consistency.sql
  ```

---

## 5. Bộ kiểm thử tự động & kết quả
File: [DataConsistencyTask113Tests.cs](../../tests/IntegrationTests/DataConsistencyTask113Tests.cs) (`4 test`)

| Tên test | Nội dung kiểm chứng |
| :--- | :--- |
| `EfModel_ContainsAllTask113OptimizationIndexes` | Xác nhận EF model có đủ toàn bộ index trên `QtkdDbContext`, `AuditDbContext`, `PaymentsDbContext` |
| `ConsistencyChecks_ReturnZeroViolations_ForSeededAndValidData` | Dữ liệu hợp lệ (bao gồm bản điều chỉnh `IsAdjustment = true` chung kỳ với bản gốc) trả `0` vi phạm ở cả 4 kiểm tra |
| `ConsistencyChecks_DetectAllFourViolationTypes` | Cố tình chèn 4 loại dữ liệu lỗi và xác nhận logic kiểm tra phát hiện đủ cả 4 vi phạm |
| `Postgres_MigrationsHaveNoPendingModelChanges_AndIndexesAndChecksPass` *(opt-in)* | Chạy trên PostgreSQL thật (`TASK113_POSTGRES_CONNECTION`): kiểm tra `HasPendingModelChanges() == false`, đủ 7 index trong `pg_indexes`, và 4 check SQL đều trả `0` |

> **Lưu ý kỹ thuật khi viết test:** Hai test `ConsistencyChecks_*` dùng các `DbContext` InMemory cô lập riêng từng test thay vì dùng chung `QtkdWebApplicationFactory` để dữ liệu lỗi cố ý của test phát hiện vi phạm không làm sai kết quả của test dữ liệu sạch.

### Kết quả chạy test thực tế
- **IntegrationTests** (`--filter "Task=112|Task=113"`): **`Passed: 11, Failed: 0, Skipped: 2`** *(2 test bỏ qua là test PostgreSQL thật opt-in: `TASK112_POSTGRES_CONNECTION` và `TASK113_POSTGRES_CONNECTION`)*
- **UnitTests** (`--filter "Task=112"`): **`Passed: 7, Failed: 0, Skipped: 0`**

### Lệnh chạy lại
```powershell
dotnet test tests/IntegrationTests/Qtkd.IntegrationTests.csproj --filter "Task=113"

# Chạy kèm kiểm tra PostgreSQL thật:
$env:TASK113_POSTGRES_CONNECTION = "Host=localhost;Port=5432;Username=postgres;Password=<mat-khau>"
dotnet test tests/IntegrationTests/Qtkd.IntegrationTests.csproj --filter "Task=113"
```

---

## 6. Truy vấn `EXPLAIN (ANALYZE, BUFFERS)` đo kiểm thực tế trên PostgreSQL
> Môi trường agent không kết nối trực tiếp được PostgreSQL nên dưới đây là 3 truy vấn chuẩn để nhóm chạy trên pgAdmin/DBeaver sau khi khởi động lại `Qtkd.Api` (tự chạy migration) và điền số `Execution Time` thực tế vào báo cáo.

### (a) Hợp đồng đến hạn tự động kích hoạt (`Approved → Active`)
```sql
EXPLAIN (ANALYZE, BUFFERS)
SELECT id, code, status, effective_from, effective_to
FROM public.contracts
WHERE status = 'Approved'
  AND effective_from <= CURRENT_DATE
  AND effective_to >= CURRENT_DATE;
```
- **Trước:** `Seq Scan on contracts`.
- **Sau:** `Index Scan / Bitmap Index Scan using ix_contracts_status_effective_dates`.

### (b) Tra cứu bảng giá `Effective` theo hợp đồng & nhóm dịch vụ
```sql
EXPLAIN (ANALYZE, BUFFERS)
SELECT id, code, version, valid_from, valid_to
FROM public.price_lists
WHERE contract_id = '<contract-uuid>'
  AND service_category = 'PORT_HANDLING'
  AND status = 'Effective'
  AND valid_from <= CURRENT_DATE
  AND valid_to >= CURRENT_DATE;
```
- **Trước:** `Index Scan using ix_price_lists_contract_id` kèm `Filter`.
- **Sau:** `Index Scan using ix_price_lists_contract_service_status_dates`.

### (c) Danh sách bảng thanh toán theo trạng thái
```sql
EXPLAIN (ANALYZE, BUFFERS)
SELECT id, statement_number, status, grand_total, created_at
FROM payments.payment_statements
WHERE status = 'Submitted'
ORDER BY created_at DESC
LIMIT 20;
```
- **Trước:** `Seq Scan on payment_statements` + `Sort`.
- **Sau:** `Index Scan Backward using ix_payment_statements_status_created_at`.

### Bảng ghi nhận kết quả đo thực tế (điền sau khi chạy trên DB nhóm)
| Truy vấn | Thời gian trước (ms) | Thời gian sau (ms) | Plan sau tối ưu |
| :--- | :---: | :---: | :--- |
| Hợp đồng `Approved → Active` | `...` | `...` | `...` |
| Bảng giá `Effective` | `...` | `...` | `...` |
| Bảng thanh toán theo trạng thái | `...` | `...` | `...` |

---

## 7. Danh sách file đã tạo / chỉnh sửa
| File | Thay đổi |
| :--- | :--- |
| [ContractConfiguration.cs](../../src/Modules/Contracts/Persistence/Configurations/ContractConfiguration.cs) | Thêm 2 composite index cho `public.contracts` |
| [PriceListConfiguration.cs](../../src/Modules/Pricing/Persistence/Configurations/PriceListConfiguration.cs) | Thêm composite index cho `public.price_lists` |
| [20261228230000_AddTask113PerformanceIndexes.cs](../../src/Api/Migrations/20261228230000_AddTask113PerformanceIndexes.cs) | Migration idempotent tạo 3 index trên `public` |
| [QtkdDbContextModelSnapshot.cs](../../src/Api/Migrations/QtkdDbContextModelSnapshot.cs) | Đồng bộ snapshot cho 3 index mới trên `QtkdDbContext` |
| [PaymentsDbContext.cs](../../src/Modules/Payments/Persistence/PaymentsDbContext.cs) | Thêm 2 composite index cho `payments.payment_statements` |
| [20261228230100_AddPaymentsPerformanceIndexes.cs](../../src/Modules/Payments/Migrations/20261228230100_AddPaymentsPerformanceIndexes.cs) | Migration idempotent tạo 2 index trên `payments` |
| [AuditSaveChangesInterceptor.cs](../../src/BuildingBlocks/Auditing/AuditSaveChangesInterceptor.cs) | Sửa bug gọi `GetDbConnection()` trên provider InMemory |
| [check-data-consistency.sql](../../scripts/check-data-consistency.sql) | Script SQL kiểm tra 4 bất biến nhất quán dữ liệu |
| [DataConsistencyTask113Tests.cs](../../tests/IntegrationTests/DataConsistencyTask113Tests.cs) | 4 automated tests (EF model indexes, 0 vi phạm, phát hiện 4 vi phạm, Postgres opt-in) |
