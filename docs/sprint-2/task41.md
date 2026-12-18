# BÁO CÁO THỰC HIỆN TASK-41: CÀI ĐẶT BẢNG DỮ LIỆU NHÓM WORKFLOW VÀ MIGRATION
> **Hệ thống Quản trị Kinh doanh (QTKD ABC Logistics)**  
> **Sprint 02** · **Nhóm Workflow (APR-01..07)** · **Người thực hiện: Hiệu**  
> Dựa trên ERD (TASK-10, TASK-11, TASK-12), tài liệu thống nhất Sprint 2 ([sprint2-approval-and-ui-spec.md](./sprint2-approval-and-ui-spec.md)) và nền tảng Migration Sprint 1 (`20261105060232_InitialCreate`).

---

## 🎯 1. Mục tiêu của Task 41

Task 41 nhằm hoàn thiện, chuẩn hóa và kiểm chứng toàn bộ lớp dữ liệu **nhóm Workflow (6 bảng)** trên PostgreSQL để làm nền tảng cho các API Engine Phê duyệt ở Sprint 2 (TASK-40 đến TASK-46, TASK-53, TASK-67):

1. **Cấu hình đầy đủ 6 thực thể Workflow theo ERD:** `workflow_definitions`, `workflow_step_definitions`, `workflow_instances`, `workflow_step_instances`, `workflow_history`, `idempotency_records`.
2. **Hỗ trợ đầy đủ 2 cơ chế giao người duyệt ở từng bước (Điểm 1-C):**
   - Giao đích danh người cụ thể (`AssigneeType = User` $\rightarrow$ `assignee_user_id`), hoặc
   - Giao theo vai trò + phòng ban (`AssigneeType = RoleInDepartment` $\rightarrow$ `assignee_role_id` + `assignee_department_id`).
3. **Siết chặt toàn vẹn dữ liệu ngay tại tầng PostgreSQL:**
   - `UNIQUE (definition_id, step_order)` trên `workflow_step_definitions`.
   - `UNIQUE` partial index cho phép tối đa 1 quy trình `Running` trên mỗi hồ sơ `(entity_type, entity_id)`.
   - `UNIQUE` partial index cho phép tối đa 1 bước `Pending` trong một lần chạy `workflow_instances` (chống race condition khi duyệt đồng thời).
   - `CHECK` bắt buộc nhập `comment` (khác `NULL` và khác khoảng trắng) khi từ chối hoặc yêu cầu chỉnh sửa trên cả `workflow_step_instances` lẫn `workflow_history`.
   - Khóa lạc quan `xmin` (`RowVersion`) trên các bảng có tranh chấp cập nhật.
4. **Đảm bảo Migration chạy sạch trên PostgreSQL của mọi máy** (cả database trắng hoàn toàn lẫn database nâng cấp từ Sprint 1, không làm mất dữ liệu hiện có).

---

## 🗄️ 2. Kiến trúc 6 Bảng Dữ liệu Nhóm Workflow

```mermaid
erDiagram
    workflow_definitions ||--o{ workflow_step_definitions : "co nhieu buoc"
    workflow_definitions ||--o{ workflow_instances : "khoi tao"
    workflow_instances ||--o{ workflow_step_instances : "gom cac buoc"
    workflow_step_definitions ||--o{ workflow_step_instances : "tham chieu"
    workflow_instances ||--o{ workflow_history : "ghi nhat ky"
    workflow_step_instances ||--o{ workflow_history : "chi tiet buoc"
```

### Tóm tắt 6 bảng trong schema `public`:

| STT | Tên bảng | Entity C# | Vai trò chính |
| :---: | :--- | :--- | :--- |
| 1 | `workflow_definitions` | `WorkflowDefinition` | Định nghĩa quy trình duyệt theo loại hồ sơ (`Contract`, `Addendum`, `PriceList`, `PaymentStatement`), phiên bản (`version >= 1`) và trạng thái kích hoạt (`is_active`). |
| 2 | `workflow_step_definitions` | `WorkflowStepDefinition` | Định nghĩa từng bước (`step_order >= 1`), cách giao người xử lý (`User` hoặc `RoleInDepartment`) và hành động khi từ chối (`on_reject`: `Rejected` / `RevisionRequested`). |
| 3 | `workflow_instances` | `WorkflowInstance` | Một lần chạy quy trình cho một hồ sơ cụ thể (`entity_type`, `entity_id`), theo dõi `status`, `current_step_order`, `started_by_user_id`, thời điểm bắt đầu/kết thúc. |
| 4 | `workflow_step_instances` | `WorkflowStepInstance` | Từng bước thực tế của một lần chạy, chốt đích danh `assignee_user_id` lúc gửi duyệt (APR-01), lưu kết quả duyệt (`acted_by_user_id`, `acted_at`, `comment`). |
| 5 | `workflow_history` | `WorkflowHistory` | Nhật ký lịch sử thao tác duyệt bất biến (chỉ thêm mới): `Submit`, `Approve`, `Reject`, `RequestRevision`, `Cancel`. |
| 6 | `idempotency_records` | `IdempotencyRecord` | Lưu kết quả theo `(user_id, idempotency_key)` và `response_body` (`jsonb`) để chống gửi lặp do mạng hoặc double-click. |

---

## 🛠️ 3. Chi tiết các Công việc đã Thực hiện

> **Lưu ý về kế thừa từ Sprint 1:** 6 bảng Workflow đã được khởi tạo khung ban đầu trong migration `20261105060232_InitialCreate`. Trong Task 41, nhóm tiếp tục **hoàn thiện, siết chặt ràng buộc còn thiếu, bổ sung index tối ưu cho Sprint 2 và tạo migration nâng cấp nối tiếp** (giữ nguyên toàn bộ dữ liệu mẫu hiện có).

### 3.1. Cập nhật Entity & Cấu hình EF Core (`src/Modules/Workflow`)

1. **`src/Modules/Workflow/Entities/WorkflowEntities.cs`**
   - Bổ sung XML documentation chuẩn cho cả 6 entity phục vụ quá trình phát triển Workflow Engine Sprint 2.
2. **`src/Modules/Workflow/Persistence/Configurations/WorkflowDefinitionConfiguration.cs`**
   - Bổ sung `Property(x => x.Version).IsRequired()` và ràng buộc `ck_workflow_definitions_version` (`version >= 1`).
   - Duy trì `uq_workflow_definitions_code_version` và `uq_workflow_definitions_entity_type_active` (`WHERE is_active = TRUE` — khớp Quyết định 6-A).
3. **`src/Modules/Workflow/Persistence/Configurations/WorkflowStepDefinitionConfiguration.cs`**
   - Duy trì đầy đủ:
     - `uq_workflow_step_definitions_definition_id_step_order` (`UNIQUE (definition_id, step_order)`).
     - `ck_workflow_step_definitions_step_order` (`step_order >= 1`).
     - `ck_workflow_step_definitions_assignee_by_type` (ép buộc `User` chỉ điền `assignee_user_id`; `RoleInDepartment` chỉ điền `assignee_role_id` + `assignee_department_id`).
4. **`src/Modules/Workflow/Persistence/Configurations/WorkflowInstanceConfiguration.cs`**
   - Bổ sung `ck_workflow_instances_current_step_order` (`current_step_order >= 1`).
   - Tách rõ tên index trong EF Core model để giữ nguyên partial unique index `uq_workflow_instances_entity_running` (`UNIQUE (entity_type, entity_id) WHERE status = 'Running'`) đồng thời bổ sung index tra cứu lịch sử `ix_workflow_instances_entity_type_entity_id` trên `(entity_type, entity_id)`.
5. **`src/Modules/Workflow/Persistence/Configurations/WorkflowStepInstanceConfiguration.cs`**
   - Bổ sung `ck_workflow_step_instances_step_order` (`step_order >= 1`).
   - Bổ sung composite index `ix_workflow_step_instances_assignee_user_id_status` trên `(assignee_user_id, status)` để tối ưu truy vấn **Hộp thư đến phê duyệt (Inbox)** và **đếm số bước `Pending` khi chọn người duyệt theo tải ít nhất (Quyết định 3-A)**.
   - Duy trì `uq_workflow_step_instances_instance_step_order`, `uq_workflow_step_instances_instance_pending` (`WHERE status = 'Pending'`) và `ck_workflow_step_instances_comment_required`.
6. **`src/Modules/Workflow/Persistence/Configurations/WorkflowHistoryConfiguration.cs`**
   - Bổ sung ràng buộc `ck_workflow_history_comment_required`:
     ```sql
     action NOT IN ('Reject', 'RequestRevision') OR (comment IS NOT NULL AND length(btrim(comment)) > 0)
     ```
     Đảm bảo bảng lịch sử bất biến cũng bắt buộc có lý do hợp lệ khi Từ chối hoặc Yêu cầu chỉnh sửa.
7. **`src/Modules/Workflow/Persistence/Configurations/IdempotencyRecordConfiguration.cs`**
   - Bổ sung index `ix_idempotency_records_expires_at` trên `expires_at` hỗ trợ dọn dẹp khóa hết hạn.
8. **`src/Modules/Workflow/Extensions/WorkflowModuleExtensions.cs`**
   - Truyền tham số schema `"public"` vào `PostgresDbContextOptions.Configure(options, connectionString, "public")` để `WorkflowDbContext` đồng bộ hoàn toàn với `QtkdDbContext`.

---

### 3.2. Tạo EF Core Migration Nâng cấp (`src/Api/Migrations`)

Đã tạo và kiểm tra bản migration mới:
- **Migration ID:** `20261202124823_HardenWorkflowSchemaConstraints`
- **Các file migration:**
  - `src/Api/Migrations/20261202124823_HardenWorkflowSchemaConstraints.cs`
  - `src/Api/Migrations/20261202124823_HardenWorkflowSchemaConstraints.Designer.cs`
  - `src/Api/Migrations/QtkdDbContextModelSnapshot.cs`
- Hỗ trợ đầy đủ cả `Up` (thêm 3 index + 4 CHECK constraint) và `Down` (gỡ bỏ sạch khi rollback), không gây mất dữ liệu cũ.

---

### 3.3. Bổ sung Automated Tests

1. **`tests/UnitTests/WorkflowSchemaUnitTests.cs` (5 test cases):**
   - Kiểm tra ánh xạ đủ 6 bảng trong schema `public`.
   - Kiểm tra `WorkflowStepDefinition` (2 chế độ giao người duyệt, `UNIQUE (definition_id, step_order)`, `ck_workflow_step_definitions_assignee_by_type`).
   - Kiểm tra `WorkflowInstance` (`uq_workflow_instances_entity_running`, `ix_workflow_instances_entity_type_entity_id`).
   - Kiểm tra `WorkflowStepInstance` & `WorkflowHistory` (`ck_workflow_step_instances_comment_required`, `ck_workflow_history_comment_required`, `uq_workflow_step_instances_instance_pending`, `ix_workflow_step_instances_assignee_user_id_status`).
   - Kiểm tra `RowVersion` (`xmin`) và `IdempotencyRecord` (`jsonb`, unique key).
2. **`tests/IntegrationTests/WorkflowSchemaTests.cs` (3 test cases):**
   - Kiểm tra không còn thay đổi model chưa tạo migration (`HasPendingModelChanges() == false`).
   - Kiểm tra script PostgreSQL sinh ra từ `IMigrator.GenerateScript()` chứa đầy đủ bảng, index và CHECK constraints.
   - Kiểm tra toàn bộ khóa ngoại liên module từ Workflow sang `users`, `roles`, `departments`.

---

## 🧪 4. Kết quả Kiểm chứng Thực tế

### 4.1. Kiểm tra đồng bộ EF Core & Test tự động
- Kiểm tra pending changes:
  ```bash
  dotnet ef migrations has-pending-model-changes --project src/Api/Qtkd.Api.csproj --no-build
  # Kết quả: No changes have been made to the model since the last migration.
  ```
- Chạy toàn bộ test solution (`dotnet test QtkdSolution.sln --no-restore -m:1`):
  - **`Qtkd.IntegrationTests`:** **44 / 44 Passed**
  - **`Qtkd.UnitTests`:** **188 / 188 Passed**

### 4.2. Kiểm thử Migration sạch & Ràng buộc trực tiếp trên PostgreSQL
1. **Kiểm thử vòng đời migration trên database trống hoàn toàn (`qtkd_verify_clean`):**
   - `0` $\rightarrow$ `20261105060232_InitialCreate` $\rightarrow$ `20261202124823_HardenWorkflowSchemaConstraints` $\rightarrow$ Rollback về `0` $\rightarrow$ Apply lại lên bản mới nhất: **Thành công 100%, không lỗi.**
2. **Kiểm thử vi phạm ràng buộc bằng SQL trực tiếp trên PostgreSQL (`ON_ERROR_STOP=1`):**
   - Trùng `(definition_id, step_order)` $\rightarrow$ Chặn đúng với `unique_violation`.
   - Giao sai chế độ `User` / `RoleInDepartment` $\rightarrow$ Chặn đúng với `check_violation`.
   - Chèn 2 bản ghi `Running` cùng `(entity_type, entity_id)` $\rightarrow$ Chặn đúng với `unique_violation` (nhưng vẫn cho phép nhiều bản ghi `Approved` + 1 bản ghi `Running`).
   - Từ chối / Yêu cầu sửa có `comment` là `NULL`, rỗng `''` hoặc chỉ khoảng trắng `'   '` trên cả `workflow_step_instances` và `workflow_history` $\rightarrow$ Chặn đúng với `check_violation`.
3. **Cập nhật database làm việc hiện tại (`qtkd_db`):**
   - Đã áp dụng thành công migration `20261202124823_HardenWorkflowSchemaConstraints` lên cả PostgreSQL cục bộ và container Docker `qtkd_postgres`.

---

## 🚀 5. Hướng dẫn đồng bộ cho các thành viên khác

Khi thành viên trong nhóm pull code mới nhất về máy, chỉ cần chạy:

```bash
dotnet ef database update --project src/Api/Qtkd.Api.csproj
```
*(Hoặc khởi động trực tiếp `dotnet run --project src/Api/Qtkd.Api.csproj`, ứng dụng sẽ tự động chạy `app.ApplyQtkdMigrations()` ở môi trường `Development` mà không ảnh hưởng dữ liệu sẵn có).*
