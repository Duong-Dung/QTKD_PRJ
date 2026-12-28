# TASK-110 — Giải thích kỹ thuật Migration bảng Audit và cơ chế ghi Snapshot bất biến

## 1. Mục tiêu của TASK-110
Trong hệ thống quản trị hợp đồng logistics, mọi thay đổi quan trọng (tạo/sửa/duyệt hợp đồng, phụ lục, bảng giá, bảng thanh toán, phiên ký điện tử...) đều cần lưu lại dấu vết kiểm toán (**Audit Trail**) để truy xuất và đối chiếu khi có sai sót hoặc tranh chấp.

Trước TASK-110:
- Module `Audit` đã có entity `AuditLog` và `AuditDbContext` nhưng **chưa có EF Core migration chính thức** cho schema `audit`.
- `EfContractAccountantStore.cs` phải chạy tạm câu lệnh `CREATE SCHEMA IF NOT EXISTS audit; CREATE TABLE IF NOT EXISTS audit.audit_logs ...` mỗi khi gán kế toán.
- **Chưa có cơ chế tự động ghi snapshot** (`BeforeJson` / `AfterJson`) khi dữ liệu nghiệp vụ thay đổi.

Sau TASK-110:
- Có migration chính thức `audit.audit_logs` chạy tự động khi khởi động backend.
- Đảm bảo **bất biến (append-only)** ở cả tầng **ORM (EF Core)** lẫn tầng **Database (PostgreSQL Trigger)**.
- Tự động ghi snapshot `BeforeJson` / `AfterJson` xuyên suốt 4 module nghiệp vụ chính (`Contracts`, `Pricing`, `Payments`, `ESign`) trong cùng transaction.

---

## 2. Kiến trúc và luồng hoạt động

```mermaid
flowchart TD
    A["API / Service nghiệp vụ\n(Contracts, Pricing, Payments, ESign)"] --> B["EF Core SaveChanges / SaveChangesAsync"]
    B --> C["AuditSaveChangesInterceptor\n(SavingChanges)"]
    C --> D["Đọc các entity thuộc danh sách theo dõi\nChụp BeforeJson / AfterJson\nLấy Actor & CorrelationId"]
    D --> E["EF Core thực thi INSERT/UPDATE/DELETE\ndữ liệu nghiệp vụ"]
    E -->|Thành công| F["SavedChanges\nGhi INSERT INTO audit.audit_logs\ncùng Connection & Transaction"]
    E -->|Thất bại| G["SaveChangesFailed\nXóa buffer tạm, không ghi log mồ côi"]
```

### Tại sao đặt `AuditSaveChangesInterceptor` ở `BuildingBlocks`?
- Các module `Contracts`, `Pricing`, `Payments`, `ESign` đều đã tham chiếu `Qtkd.BuildingBlocks`.
- Đặt interceptor trong [AuditSaveChangesInterceptor.cs](../../src/BuildingBlocks/Auditing/AuditSaveChangesInterceptor.cs) giúp tái sử dụng cho mọi `DbContext` mà **không gây tham chiếu vòng** giữa các module.
- Khi ghi log trong `SavedChanges`/`SavedChangesAsync`, interceptor dùng trực tiếp `db.Database.GetDbConnection()` và `CurrentTransaction` để bản ghi audit luôn **đồng bộ giao dịch (atomic)** với thao tác nghiệp vụ.

---

## 3. Chi tiết cấu trúc bảng `audit.audit_logs`

File migration: [20261227152000_InitialAuditSchema.cs](../../src/Modules/Audit/Migrations/20261227152000_InitialAuditSchema.cs)

| Cột | Kiểu dữ liệu | Ý nghĩa |
| :--- | :--- | :--- |
| `id` | `uuid` (PK) | Khóa chính (`Guid.CreateVersion7()`) |
| `entity_type` | `varchar(100)` | Tên entity (`Contract`, `ContractAddendum`, `PriceList`, `PaymentStatement`, ...) |
| `entity_id` | `varchar(100)` | Khóa chính của bản ghi bị tác động |
| `action` | `varchar(50)` | `Create`, `Update`, `Delete`, `Approve`, `Reject`, `Transition` |
| `actor` | `varchar(150)` | Người thao tác (lấy từ JWT/HttpContext; nếu chạy job nền thì là `"system"`) |
| `timestamp` | `timestamptz` | Thời điểm phát sinh (UTC) |
| `before_json` | `jsonb` | Toàn bộ giá trị cột **trước** khi thay đổi (`null` nếu `Create`) |
| `after_json` | `jsonb` | Toàn bộ giá trị cột **sau** khi thay đổi (`null` nếu `Delete`) |
| `note` | `varchar(1000)` | Ghi chú bổ sung (tùy chọn) |
| `correlation_id` | `varchar(100)` | Mã truy vết request (`X-Correlation-Id` hoặc `TraceIdentifier`) |
| `created_at` | `timestamptz` | Thời điểm tạo bản ghi log |
| `updated_at` | `timestamptz` | Luôn để `null` vì bảng bất biến |

### Các Index phục vụ tra cứu nhanh
- `ix_audit_logs_entity_type_entity_id` — tra cứu lịch sử của một hồ sơ cụ thể.
- `ix_audit_logs_timestamp` — lọc theo khoảng thời gian.
- `ix_audit_logs_entity_type_entity_id_timestamp` — index composite tối ưu truy vấn timeline hồ sơ theo thứ tự thời gian.

---

## 4. Đảm bảo tính bất biến (`Append-Only`) 2 lớp

1. **Tầng Database (PostgreSQL Trigger):**
   - Migration tạo function `audit.prevent_audit_logs_mutation()` và trigger `trg_audit_logs_immutable` (`BEFORE UPDATE OR DELETE ON audit.audit_logs`).
   - Mọi lệnh `UPDATE` hoặc `DELETE` trực tiếp vào bảng `audit.audit_logs` đều bị chặn và trả lỗi:
     `audit.audit_logs is append-only; UPDATE/DELETE is not permitted.`
2. **Tầng ORM (`AuditDbContext`):**
   - Ghi đè `SaveChanges()` và `SaveChangesAsync()` trong [AuditDbContext.cs](../../src/Modules/Audit/Persistence/AuditDbContext.cs).
   - Nếu có bất kỳ `AuditLog` nào ở trạng thái `Modified` hoặc `Deleted`, ném `InvalidOperationException` ngay trước khi gửi SQL xuống database.

---

## 5. Các entity được tự động ghi Snapshot
Trong `AuditSaveChangesInterceptor`, danh sách entity đang được theo dõi gồm:
- Module `Contracts`: `Contract`, `ContractAddendum`, `ContractAttachment`
- Module `Pricing`: `PriceList`, `PriceItem`
- Module `Payments`: `PaymentStatement`, `PaymentLine`
- Module `ESign`: `EsignSession`

### Quy tắc xác định `Action`
- `EntityState.Added` → `Create` (lưu `AfterJson`).
- `EntityState.Deleted` → `Delete` (lưu `BeforeJson`).
- `EntityState.Modified` (có ít nhất 1 cột khác giá trị ban đầu, bỏ qua `RowVersion`/`xmin`):
  - Nếu cột `Status` đổi sang `Approved` → `Approve`.
  - Nếu cột `Status` đổi sang `Rejected` → `Reject`.
  - Nếu cột `Status` đổi sang trạng thái khác → `Transition`.
  - Ngược lại → `Update`.

### An toàn bộ nhớ và luồng
- Dùng `ConditionalWeakTable<DbContext, List<PendingAuditEntry>>` để lưu tạm danh sách bản ghi đang chờ ghi theo từng instance `DbContext`.
- Khi `SaveChanges` lỗi (`SaveChangesFailed`/`SaveChangesFailedAsync`), buffer tạm của `DbContext` đó được xóa ngay để không sinh bản ghi log sai.
- Dùng `sp.GetService<AuditSaveChangesInterceptor>()` khi gắn vào các module để không làm lỗi các test đơn lẻ không đăng ký `AddAuditModule`.

---

## 6. Danh sách file đã tạo / chỉnh sửa
| File | Thay đổi |
| :--- | :--- |
| [AuditSaveChangesInterceptor.cs](../../src/BuildingBlocks/Auditing/AuditSaveChangesInterceptor.cs) | Tạo interceptor tự động chụp & ghi snapshot JSON bất biến |
| [20261227152000_InitialAuditSchema.cs](../../src/Modules/Audit/Migrations/20261227152000_InitialAuditSchema.cs) | Tạo migration chính thức, index và trigger bất biến `trg_audit_logs_immutable` |
| [AuditDbContext.cs](../../src/Modules/Audit/Persistence/AuditDbContext.cs) | Thêm composite index và kiểm tra append-only trong `SaveChanges`/`SaveChangesAsync` |
| [AuditModuleExtensions.cs](../../src/Modules/Audit/Extensions/AuditModuleExtensions.cs) | Đăng ký `AddHttpContextAccessor()` và singleton `AuditSaveChangesInterceptor` |
| [PersistenceExtensions.cs](../../src/Api/Extensions/PersistenceExtensions.cs) | Chạy `AuditDbContext.Database.Migrate()` trong `ApplyQtkdMigrations()` |
| [EfContractAccountantStore.cs](../../src/Modules/Contracts/Accountants/EfContractAccountantStore.cs) | Xóa đoạn SQL `CREATE SCHEMA / CREATE TABLE IF NOT EXISTS` tạm |
| [ContractsModuleExtensions.cs](../../src/Modules/Contracts/Extensions/ContractsModuleExtensions.cs) | Gắn interceptor vào `ContractsDbContext` |
| [PricingModuleExtensions.cs](../../src/Modules/Pricing/Extensions/PricingModuleExtensions.cs) | Gắn interceptor vào `PricingDbContext` |
| [PaymentsModuleExtensions.cs](../../src/Modules/Payments/Extensions/PaymentsModuleExtensions.cs) | Gắn interceptor vào `PaymentsDbContext` |
| [ESignModuleExtensions.cs](../../src/Modules/ESign/Extensions/ESignModuleExtensions.cs) | Gắn interceptor vào `ESignDbContext` |

---

## 7. Cách kiểm tra sau khi chạy lại backend
1. Khởi động lại `Qtkd.Api` (`dotnet run`) để migration `20261227152000_InitialAuditSchema` tự động chạy trên database `qtkd_db`.
2. Thực hiện một thao tác nghiệp vụ (ví dụ tạo/sửa hợp đồng, tạo bảng giá hoặc lập bảng thanh toán).
3. Kiểm tra bằng SQL trên PostgreSQL:
   ```sql
   SELECT entity_type, entity_id, action, actor, timestamp, before_json, after_json
   FROM audit.audit_logs
   ORDER BY timestamp DESC
   LIMIT 10;
   ```
4. Thử kiểm tra tính bất biến (kỳ vọng báo lỗi trigger):
   ```sql
   DELETE FROM audit.audit_logs;
   ```
