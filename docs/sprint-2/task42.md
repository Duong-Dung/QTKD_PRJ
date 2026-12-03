# BÁO CÁO THỰC HIỆN TASK-42: SEED QUY TRÌNH MẶC ĐỊNH CHO HỢP ĐỒNG
> **Hệ thống Quản trị Kinh doanh (QTKD ABC Logistics)**  
> **Sprint 02** · **PBI: PB-13** · **Người thực hiện: Hiệu**  
> Dựa trên thống nhất Sprint 2 ([sprint2-approval-and-ui-spec.md](./sprint2-approval-and-ui-spec.md)) và nền tảng Seeder từ TASK-14.

---

## 🎯 1. Mục tiêu của TASK-42

1. **Nâng cấp quy trình duyệt mặc định cho Hợp đồng (`CONTRACT_APPROVAL`, v1)** theo đúng luồng nghiệp vụ 3 cấp:
   **Kinh doanh (Quản lý) $\rightarrow$ Pháp chế $\rightarrow$ Ban Giám đốc**, mỗi bước cấu hình mặc định theo **Vai trò + Phòng ban** (`AssigneeType = RoleInDepartment`).
2. **Bổ sung người dùng mẫu đầy đủ cho cả 3 bước**, đặc biệt có **tối thiểu 2 Manager thuộc Phòng Kinh doanh (`KD`)** để phục vụ:
   - Kiểm thử thuật toán **chọn người duyệt ít việc nhất (Least-Loaded)** theo Quyết định 3-A.
   - Kiểm thử **phân quyền ngữ cảnh APR-01** (Manager A không thể duyệt hồ sơ đang được giao đích danh cho Manager B).
3. **Đảm bảo dữ liệu mẫu chỉ được seed ở môi trường `Development`**, không tự động chạy ở `Staging`/`Production`.
4. **Đảm bảo tính Idempotent & tương thích ngược**: chạy lại trên database cũ (đang có quy trình 2 bước từ Sprint 1) hoặc database trắng hoàn toàn đều tự đồng bộ sạch sẽ, không trùng khóa.

---

## 🛠️ 2. Chi tiết các Thay đổi đã Thực hiện

### 2.1. Cập nhật Quy trình mặc định 3 bước & Người dùng mẫu ([QtkdDataSeeder.cs](file:///d:/Hocki7/PT%20HTTT%20Hi%E1%BB%87n%20%C4%91%E1%BA%A1i/%C4%90%E1%BB%93%20%C3%A1n/QTKD_PRJ/src/Api/Persistence/QtkdDataSeeder.cs))

#### A. Luồng 3 bước của `CONTRACT_APPROVAL` (v1, `EntityType = Contract`, `IsActive = true`):

| Bước | Tên bước | Cách giao | Vai trò + Phòng ban | Khi từ chối (`OnReject`) |
| :---: | :--- | :---: | :---: | :---: |
| **1** | Quản lý Kinh doanh rà soát & duyệt cấp phòng | `RoleInDepartment` | `MANAGER` + `KD` | `RevisionRequested` |
| **2** | Pháp chế rà soát hồ sơ & pháp lý | `RoleInDepartment` | `MANAGER` + `PC` | `RevisionRequested` |
| **3** | Ban Giám đốc phê duyệt hợp đồng | `RoleInDepartment` | `DIRECTOR` + `BGD` | `Rejected` |

> **Xử lý nâng cấp an toàn cho DB có sẵn từ Sprint 1:**  
> Do bảng `workflow_step_definitions` có ràng buộc `uq_workflow_step_definitions_definition_id_step_order`, seeder thực hiện dịch thứ tự bước theo chiều giảm dần (`Step 2 -> 3`, lưu DB $\rightarrow$ `Step 1 -> 2`, lưu DB $\rightarrow$ thêm mới bước Quản lý Kinh doanh vào `Step 1`) để tránh xung đột khóa duy nhất khi nâng cấp từ bản 2 bước cũ.

#### B. Người dùng mẫu phục vụ quy trình (Mật khẩu chuẩn hóa BCrypt: `Password123!`):

| Bước phục vụ | Username | Họ và tên | Phòng ban | Vai trò | Mục đích kiểm thử |
| :---: | :--- | :--- | :---: | :---: | :--- |
| Soạn & gửi | `nv_kinhdoanh` | Phạm Nhân Viên KD | `KD` | `STAFF` | Tạo hợp đồng & bấm Gửi trình duyệt |
| **Bước 1 (A)** | `tp_kinhdoanh` | Lê Trưởng Kinh Doanh | `KD` | `MANAGER` | Manager KD thứ nhất (nhận hồ sơ 1) |
| **Bước 1 (B)** | **`tp_kinhdoanh_2`** *(mới)* | Đặng Quản Lý Kinh Doanh 2 | `KD` | `MANAGER` | Manager KD thứ hai (demo Least-Loaded & chặn chéo APR-01) |
| **Bước 2** | `tp_phapche` | Hoàng Pháp Chế | `PC` | `MANAGER` | Nhân sự Pháp chế rà soát hồ sơ |
| **Bước 3** | `giamdoc` | Trần Giám Đốc | `BGD` | `DIRECTOR` | Ban Giám đốc phê duyệt cuối cùng |

---

### 2.2. Giới hạn Seed chỉ chạy ở môi trường Development ([PersistenceExtensions.cs](file:///d:/Hocki7/PT%20HTTT%20Hi%E1%BB%87n%20%C4%91%E1%BA%A1i/%C4%90%E1%BB%93%20%C3%A1n/QTKD_PRJ/src/Api/Extensions/PersistenceExtensions.cs))

- Trong `SeedQtkdDataAsync(this WebApplication app)`:
  - Kiểm tra bắt buộc `if (!app.Environment.IsDevelopment()) return app;` trước khi đọc cờ `Database:SeedOnStartup` và chạy `QtkdDataSeeder.SeedAsync(db)`. Nhờ vậy kể cả khi `Database:MigrateOnStartup` được bật ở Production/Staging thì dữ liệu mẫu vẫn tuyệt đối không bị nạp vào.
- Trong `ApplyQtkdMigrations(this WebApplication app)`:
  - Chỉ thực hiện `db.Database.Migrate()`, loại bỏ việc gọi `IdentityDbSeeder` trước `QtkdDataSeeder` để tránh sinh lệch mã phòng ban (`QTHU`/`KTNV`) hoặc lệch GUID cố định trên database trống mới dựng.

---

### 2.3. Kiểm thử tự động

1. **[DataSeederTests.cs](file:///d:/Hocki7/PT%20HTTT%20Hi%E1%BB%87n%20%C4%91%E1%BA%A1i/%C4%90%E1%BB%93%20%C3%A1n/QTKD_PRJ/tests/IntegrationTests/DataSeederTests.cs):**
   - Kiểm tra quy trình `CONTRACT_APPROVAL` có đủ 3 bước đúng thứ tự `KD (MANAGER) -> PC (MANAGER) -> BGD (DIRECTOR)`.
   - Kiểm tra phòng Kinh doanh có tối thiểu 2 `MANAGER` (`tp_kinhdoanh` và `tp_kinhdoanh_2`), phòng Pháp chế và Ban Giám đốc đều có nhân sự phù hợp.
   - Kiểm tra tính Idempotent khi gọi `SeedAsync` liên tiếp 2 lần.
2. **[SeedEnvironmentTests.cs](file:///d:/Hocki7/PT%20HTTT%20Hi%E1%BB%87n%20%C4%91%E1%BA%A1i/%C4%90%E1%BB%93%20%C3%A1n/QTKD_PRJ/tests/IntegrationTests/SeedEnvironmentTests.cs):**
   - Xác minh `SeedQtkdDataAsync()` **không nạp dữ liệu** khi môi trường là `Production` (kể cả khi `Database:SeedOnStartup = true`).
   - Xác minh `SeedQtkdDataAsync()` **nạp đủ 3 bước và $\ge 2$ Manager Kinh doanh** khi môi trường là `Development`.

---

## 🧪 3. Kết quả Kiểm chứng

- Chạy `dotnet test QtkdSolution.sln --no-restore -m:1`:
  - **`Qtkd.IntegrationTests`:** **46 / 46 Passed**
  - **`Qtkd.UnitTests`:** **188 / 188 Passed**
- Kiểm tra trực tiếp trên PostgreSQL `qtkd_db` xác nhận đủ 3 bước quy trình `CONTRACT_APPROVAL` và 8 tài khoản mẫu (trong đó có `tp_kinhdoanh` và `tp_kinhdoanh_2` cùng thuộc phòng `KD`, vai trò `MANAGER`).
