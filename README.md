# HỆ THỐNG QUẢN TRỊ KINH DOANH (CÔNG TY ABC)
### Đồ án môn học: Phát Triển Ứng Dụng Hệ Thống Thông Tin Hiện Đại
**Trường Đại học Khoa học Tự nhiên - ĐHQG TP.HCM | Khoa Công Nghệ Thông Tin**

---

## 📖 1. Giới thiệu Đề tài

Hệ thống được phát triển nhằm tin học hóa và tối ưu hóa toàn diện vòng đời hồ sơ kinh doanh cho **Công ty Cổ phần ABC** – một doanh nghiệp hoạt động trong lĩnh vực cung cấp dịch vụ logistics, khai thác cảng biển, vận tải hàng hóa, bốc xếp và lưu kho.

### 🎯 Mục tiêu cốt lõi:
- **Tập trung hóa dữ liệu**: Quản lý thống nhất thông tin khách hàng, hợp đồng dịch vụ, phụ lục hợp đồng, biểu giá linh hoạt theo thời gian, sản lượng thực tế và bảng thanh toán.
- **Workflow phê duyệt tự động & linh hoạt**: Hỗ trợ quy trình trình duyệt nhiều cấp (Kinh doanh -> Pháp chế -> Ban Giám đốc), loại bỏ hoàn toàn việc phê duyệt qua giấy tờ thủ công hoặc email rời rạc.
- **Tính toán chính xác & Chống thất thoát**: Tự động tính toán bảng thanh toán đối soát giữa sản lượng khai thác thực tế và biểu giá có hiệu lực, hỗ trợ snapshot đơn giá tại thời điểm phát sinh để đảm bảo toàn vẹn dữ liệu lịch sử.
- **Chữ ký điện tử (E-Signature) & Thông báo**: Tích hợp luồng ký điện tử sau phê duyệt và hệ thống thông báo đa kênh theo thời gian thực.
- **Bảo mật & Kiểm toán chặt chẽ**: Phân quyền RBAC theo ngữ cảnh công việc và ghi nhận nhật ký kiểm toán (Audit Trail) bất biến qua cơ chế snapshot.

---

## 👥 2. Thành viên Nhóm & Phân công Trách nhiệm

Dự án gồm **5 thành viên**, đảm nhiệm các module và vai trò chuyên trách như sau:

| STT | Thành viên | Vai trò chính | Module / Trách nhiệm chính |
| :---: | :--- | :--- | :--- |
| 1 | **Hảo** | Quản lý dự án, UI/UX & Frontend Lead | Quản lý tiến độ GitHub Projects/Issues, thiết kế Figma Style Guide/Prototype, xây dựng nền tảng giao diện React và các màn hình chính (Khách hàng, Hợp đồng, Phê duyệt, Bảng giá, Thanh toán). |
| 2 | **Huy** | Technical Architect & Workflow Specialist | Thiết kế và lập trình Workflow Engine data-driven, xử lý chống double-submit và race condition khi duyệt, tối ưu optimistic locking và review chéo kiến trúc. |
| 3 | **Hoàng** | Business Logic Lead (Hợp đồng & Nghiệp vụ) | Thiết kế và cài đặt module Khách hàng, Hợp đồng, Phụ lục hợp đồng; Contract State Machine (CTR-01..07); kiểm thử tích hợp và E2E. |
| 4 | **Hiệu** | Database & Financial Calculation Specialist | Thiết kế ERD chuẩn, quy ước CSDL, migration PostgreSQL; lập trình module Bảng giá (versioning, daterange), Sản lượng khai thác và Bộ tính bảng thanh toán (Payment Calculator). |
| 5 | **Dũng** | DevOps, Platform & Infrastructure Lead | Khởi tạo repo GitHub, thiết lập hạ tầng Docker Compose (PostgreSQL, RabbitMQ), dựng khung Solution .NET Modular Monolith, GitHub Actions CI/CD pipeline, module Identity (JWT/RBAC), Outbox Pattern, Notification, Audit Log và E-Sign Service mô phỏng. |

---

## 🏛️ 3. Kiến trúc Hệ thống & Ngăn xếp Công nghệ (Tech Stack)

### 3.1. Kiến trúc phần mềm: **Modular Monolith**
Hệ thống được tổ chức theo mô hình **Modular Monolith** kết hợp nguyên lý **Domain-Driven Design (DDD)** và **Clean Architecture** bên trong từng module:
- Mỗi module nghiệp vụ sở hữu DbContext, domain model, repository và logic độc lập.
- Giảm thiểu phụ thuộc trực tiếp giữa các module: giao tiếp qua **In-memory Contracts/Interfaces** hoặc thông qua **Domain/Integration Events** bất đồng bộ qua RabbitMQ với **Outbox Pattern** để đảm bảo tính nhất quán (Eventual Consistency).

### 3.2. Công nghệ sử dụng:
- **Backend**: C# 13 / .NET 10 Web API (Modular Monolith)
- **Database**: PostgreSQL 16 (hỗ trợ kiểu `numeric(18,2)`, `timestamptz`, `daterange` với `EXCLUDE USING gist`)
- **Event Bus / Message Broker**: RabbitMQ
- **Object Storage / Attachments**: Local Volume / MinIO
- **Frontend**: React 18 / 19 + TypeScript + Vite + Tailwind CSS / Vanilla CSS
- **Containerization & CI**: Docker, Docker Compose, GitHub Actions CI/CD
- **Testing**: xUnit, FluentAssertions, Moq, Testcontainers
- **Tài liệu & Thiết kế**: Swagger/OpenAPI, PlantUML, Draw.io, Figma

---

## 📁 4. Cấu trúc Dự án (Dự kiến)

```text
QTKD_Project/
├── .github/                             # GitHub config & workflows
│   ├── ISSUE_TEMPLATE/                  # Template Issue cho Feature/Bug
│   ├── workflows/ci.yml                 # Pipeline GitHub Actions CI tự động build & test
│   └── pull_request_template.md         # Template PR có checklist DoD
├── docs/                                # Tài liệu kỹ thuật dự án
│   ├── design/                          # Quyết định kiến trúc (concurrency, addendum, payment)
│   ├── uml/                             # Sơ đồ Use case, Class, Sequence diagrams
│   ├── db-conventions.md                # Quy ước thiết kế CSDL
│   └── sprint1-db-migration-guide.md    # Hướng dẫn CSDL & Migration Sprint 1 (TASK-13)
├── src/                                 # Mã nguồn chính
│   ├── Api/                             # Web API Host (chứa Entrypoint, Swagger, Middleware)
│   ├── BuildingBlocks/                  # Thư viện dùng chung (Outbox, MediatR, EventBus, Common)
│   ├── Modules/                         # Các module nghiệp vụ độc lập
│   │   ├── Identity/                    # Xác thực JWT, User, Role, Phân quyền RBAC
│   │   ├── Customers/                   # Quản lý khách hàng
│   │   ├── Contracts/                   # Hợp đồng & Phụ lục, State machine
│   │   ├── Pricing/                     # Biểu giá, Versioning, GiST constraint
│   │   ├── Production/                  # Ghi nhận sản lượng theo kỳ, khóa kỳ
│   │   ├── Payments/                    # Bảng thanh toán, snapshot đơn giá
│   │   ├── Workflow/                    # Engine phê duyệt data-driven, Inbox, Timeline
│   │   ├── ESign/                       # Dịch vụ mô phỏng ký số, Webhook HMAC
│   │   ├── Notification/                # Thông báo người dùng, SignalR
│   │   └── Audit/                       # Audit interceptor ghi snapshot JSON
│   └── Web/                             # Giao diện Frontend (React + Vite + TypeScript)
├── tests/                               # Kiểm thử tự động
│   ├── UnitTests/                       # Kiểm thử đơn vị các domain rule & calculator
│   └── IntegrationTests/                # Kiểm thử tích hợp với Testcontainers
├── docker-compose.yml                   # Khởi chạy PostgreSQL, RabbitMQ, pgAdmin
├── CONTRIBUTING.md                      # Quy ước nhánh, commit & quy trình review
├── README.md                            # Giới thiệu tổng quan & hướng dẫn
└── .gitignore                           # Cấu hình bỏ qua file rác / build output
```

---

## 🚀 5. Hướng Dẫn Chạy Cục Bộ Dành Cho Cả 5 Thành Viên (Local Quickstart)

Tất cả 5 thành viên nhóm (**Hảo, Huy, Hoàng, Hiệu, Dũng**) cần thực hiện các bước sau để thiết lập môi trường và chạy dự án trên máy cá nhân:

### 5.1. Yêu cầu tiên quyết:
- [.NET 10.0 SDK](https://dotnet.microsoft.com/download).
- [Docker Desktop](https://www.docker.com/products/docker-desktop/) đã được cài đặt và đang chạy.
- [Git](https://git-scm.com/).

### 5.2. Bước 1: Chạy hệ thống bằng Docker Compose

Dự án hỗ trợ **2 chế độ chạy** tùy theo nhu cầu:

#### Cách A: Chạy nhanh toàn bộ Backend + Hạ tầng (Phù hợp khi clone sạch / demo / chạy thử)
Chỉ cần có **Docker Desktop**, tại thư mục gốc dự án chạy:
```bash
docker compose up -d --build
```
Lệnh này sẽ tự động build & khởi chạy 4 container: `postgres`, `rabbitmq`, `pgadmin` và `api` (lắng nghe tại `http://localhost:5210`, tự động chạy EF Core Migration và Seed dữ liệu mẫu).
- Kiểm tra API đã sẵn sàng: [http://localhost:5210/health](http://localhost:5210/health) (`Healthy`)
- Mở Swagger UI: [http://localhost:5210/swagger](http://localhost:5210/swagger)

#### Cách B: Chỉ chạy hạ tầng Docker (Khi lập trình & debug Backend bằng `dotnet run`)
Tại thư mục gốc dự án `QTKD_PRJ`, chạy một trong các lệnh sau:

- **Trên Windows PowerShell**:
  ```powershell
  # Cách 1: Sử dụng script tự động (Khuyên dùng)
  .\scripts\run-infra.ps1

  # Cách 2: Dùng lệnh docker compose trực tiếp
  docker compose up -d postgres rabbitmq pgadmin
  # (Lưu ý: Chỉ bật 3 service hạ tầng, KHÔNG bật container api để dành port 5210 cho dotnet run ngoài máy)
  ```
- **Trên macOS / Linux**:
  ```bash
  chmod +x ./scripts/*.sh
  ./scripts/run-infra.sh
  # Hoặc: docker compose up -d postgres rabbitmq pgadmin
  ```

> ⚠️ **Lưu ý quan trọng**: Nếu chạy Backend bằng `dotnet run` ngoài máy, **chỉ khởi chạy 3 dịch vụ nền** (`postgres`, `rabbitmq`, `pgadmin`) để tránh xung đột cổng `5210` với container `api`.

#### 📌 Hướng dẫn truy cập và quản lý Database qua pgAdmin 4 (Web UI):
1. **Truy cập:** Mở trình duyệt vào [http://localhost:5050](http://localhost:5050) (Hệ thống đã cấu hình tự động đăng nhập, không cần nhập Email/Password).
2. **Nếu xuất hiện hộp thoại "Unlock Saved Passwords / Master Password":** Nhập mật khẩu `admin` rồi bấm **OK** (hoặc bấm **Cancel** / **Reset Master Password** nếu muốn bỏ qua).
3. **Thêm kết nối vào Database (làm 1 lần đầu tiên):**
   - Click chuột phải vào **Servers** (ở cột bên trái) $\rightarrow$ chọn **Register** $\rightarrow$ chọn **Server...**
   - **Tab General:** Nhập Name bất kỳ (ví dụ: `QTKD Postgres`).
   - **Tab Connection:**
     - **Host name/address:** `postgres` *(Bắt buộc nhập chữ `postgres` vì pgAdmin và Postgres cùng nằm trong mạng Docker)*
     - **Port:** `5432`
     - **Maintenance database:** `qtkd_db`
     - **Username:** `postgres`
     - **Password:** `postgres`
     - Tích chọn **Save password?** rồi nhấn nút **Save**.
4. **Kiểm tra dữ liệu:** Vào `Servers` $\rightarrow$ `QTKD Postgres` $\rightarrow$ `Databases` $\rightarrow$ `qtkd_db` $\rightarrow$ `Schemas` $\rightarrow$ `public` $\rightarrow$ `Tables` để xem đầy đủ các bảng dữ liệu. *(Lưu ý: Mọi dữ liệu được lưu bền vững vào Docker Volume `qtkd_postgres_data`, không bị mất khi tắt Docker/tắt máy).*

#### 📌 Thông tin kết nối các dịch vụ hạ tầng:
| Dịch vụ | Địa chỉ truy cập | Thông tin đăng nhập | Mục đích sử dụng |
| :--- | :--- | :--- | :--- |
| **PostgreSQL 16** | `localhost:5432` | User: `postgres`<br>Pass: `postgres`<br>Database: `qtkd_db` | Cơ sở dữ liệu chính, tự động khởi tạo 10 schemas cho các module |
| **pgAdmin 4 (Web UI)** | [http://localhost:5050](http://localhost:5050) | Email: `admin@qtkd.com`<br>Pass: `admin`<br>Master Pass: `admin` | Giao diện đồ họa xem bảng, truy vấn SQL, kiểm tra dữ liệu |
| **RabbitMQ Management** | [http://localhost:15672](http://localhost:15672) | User: `guest`<br>Pass: `guest` | Bảng điều khiển giám sát Message Queues & Event Bus |
| **RabbitMQ AMQP** | `localhost:5672` | User: `guest`<br>Pass: `guest` | Cổng kết nối trao đổi sự kiện bất đồng bộ |

> **Khi muốn dừng toàn bộ hạ tầng**: Chạy `.\scripts\stop-infra.ps1` (hoặc `docker compose down`).

---

### 5.3. Bước 2: Chạy kiểm thử tự động (Unit Tests & Integration Tests — Sprint 1–3)
- **Chạy toàn bộ Unit Tests** (chạy nhanh bằng InMemory DB, không cần Docker; gồm các bộ `TASK-67`, `TASK-74`, `TASK-79`, `TASK-87`, `TASK-88`, `TASK-90`):
  ```bash
  dotnet test tests/UnitTests/Qtkd.UnitTests.csproj --configuration Release
  ```
- **Chạy Integration Tests Sprint 3 với PostgreSQL 16 thật (Testcontainers)** *(yêu cầu Docker Desktop đang chạy — gồm `TASK-74` ràng buộc `EXCLUDE USING gist`, `TASK-79` nhập sản lượng CSV 1 transaction, `TASK-84` migration/seed Kế toán phụ trách, `TASK-94` toàn chuỗi Bảng giá → Sản lượng → Chốt kỳ → Gán Kế toán → Bảng thanh toán → Đối soát → Gửi duyệt)*:
  ```bash
  dotnet test tests/IntegrationTests/Qtkd.IntegrationTests.csproj --configuration Release --filter "Task=74|Task=79|Task=94|FullyQualifiedName~ContractPaymentOwnerTask84Tests|FullyQualifiedName~PricingSchemaAndSeedTests"
  ```
- **Chạy riêng từng bộ test Sprint 3 theo mã task**:
  ```bash
  dotnet test tests/UnitTests/Qtkd.UnitTests.csproj --filter "Task=74|Task=79|Task=90"
  dotnet test tests/IntegrationTests/Qtkd.IntegrationTests.csproj --filter "Task=74|Task=79|Task=94"
  ```
- **Kiểm tra Frontend TypeCheck & Build**:
  ```bash
  cd src/Web
  npm ci
  npm run build
  ```

---

### 5.4. Bước 3: Khởi chạy Backend Web API (.NET Modular Monolith)
*(Bỏ qua bước này nếu bạn đã chạy Cách A `docker compose up -d --build` ở Bước 1)*

Khởi chạy máy chủ API:
```bash
dotnet run --project src/Api/Qtkd.Api.csproj --launch-profile http
```

Mở trình duyệt truy cập:
- **Swagger UI (Danh mục API đầy đủ 10 Module)**: [http://localhost:5210/swagger](http://localhost:5210/swagger) (hoặc [http://localhost:5210/](http://localhost:5210/))
- **Health Check Endpoint**: [http://localhost:5210/health](http://localhost:5210/health) (Trả về `Healthy`)
- **System Status Endpoint**: [http://localhost:5210/api/v1/system/status](http://localhost:5210/api/v1/system/status)

#### 🔐 Danh sách Tài khoản Mẫu theo Vai trò (Seed tự động trong môi trường `Development`)
Tất cả tài khoản mẫu dùng chung mật khẩu mặc định: **`Password123!`** (băm bằng BCrypt).

| Tên đăng nhập (`Username`) | Vai trò (`Role`) | Phòng ban | Họ tên hiển thị | Quyền / Mục đích thử nghiệm |
| :--- | :--- | :--- | :--- | :--- |
| `admin` | `ADMIN` | Quản trị hệ thống (`QT`) | Nguyễn Quản Trị | Toàn quyền: quản trị người dùng (`users.manage`), cấu hình quy trình (`workflow.configure`), gán Kế toán phụ trách (`contract.assign_accountant`) |
| `giamdoc` | `DIRECTOR` | Ban Giám đốc (`BGD`) | Trần Giám Đốc | Duyệt bước cuối quy trình hợp đồng / phụ lục / bảng giá / bảng thanh toán (`workflow.approve`) |
| `tp_kinhdoanh` | `MANAGER` | Kinh doanh (`KD`) | Lê Trưởng Kinh Doanh | Duyệt bước 1 quy trình hợp đồng & bảng giá; demo chọn người ít việc nhất (`TASK-67`) |
| `tp_kinhdoanh_2` | `MANAGER` | Kinh doanh (`KD`) | Đặng Quản Lý Kinh Doanh 2 | Trưởng phòng KD thứ 2; demo `APR-01` (Quản lý A không duyệt được hồ sơ giao Quản lý B) |
| `tp_phapche` | `MANAGER` | Pháp chế (`PC`) | Hoàng Pháp Chế | Duyệt bước 2 quy trình hợp đồng / bước 1 phụ lục |
| `tp_ketoan` | `MANAGER` | Tài chính Kế toán (`TCKT`) | Đỗ Kế Toán Trưởng | Gán/đổi Kế toán phụ trách (`contract.assign_accountant`), duyệt bước 1 quy trình bảng thanh toán (`PaymentStatement`) |
| `nv_ketoan_1` | `STAFF` | Tài chính Kế toán (`TCKT`) | Nguyễn Kế Toán 1 | Nhân viên Kế toán phụ trách hợp đồng: lập bảng thanh toán (`TASK-88`), gửi duyệt bảng thanh toán đã đối soát |
| `nv_ketoan_2` | `STAFF` | Tài chính Kế toán (`TCKT`) | Trần Kế Toán 2 | Nhân viên Kế toán thứ 2: demo phân quyền chỉ Kế toán phụ trách mới được lập bảng thanh toán (người khác nhận `403`) |
| `nv_kinhdoanh` | `STAFF` | Kinh doanh (`KD`) | Phạm Nhân Viên KD | Tạo & sửa khách hàng, soạn hợp đồng / phụ lục / bảng giá, gửi duyệt |
| `tp_khaithac` | `MANAGER` | Khai thác (`KT`) | Lý Trưởng Phòng Khai Thác | Quản lý sản lượng, chốt kỳ & mở khóa kỳ (`production.manage`, `production.unlock`), đối soát với khách hàng (`payment.reconcile`) |
| `nv_khaithac` | `STAFF` | Khai thác (`KT`) | Vũ Khai Thác | Nhập sản lượng trực tiếp / nhập từ file CSV (`TASK-78`, `TASK-79`), tạo & chốt kỳ, đối soát bảng thanh toán (`payment.reconcile`) |
| `nv_khaithac_2` | `STAFF` | Khai thác (`KT`) | Bùi Nhân Viên Khai Thác 2 | Nhân viên Khai thác thứ 2 để demo phối hợp ghi nhận sản lượng và đối soát |

#### 📦 Dữ liệu Mẫu Sprint 3 (Seed tự động & File mẫu)
- **Khách hàng mẫu**: `CUST-0001` (Công ty Cổ phần Vận tải Biển Đông — `Active`), `CUST-0002` (Công ty TNHH Logistics Nam Á — `Active`).
- **Danh mục dịch vụ & đơn vị tính chuẩn** (`public.service_categories`, `public.units_of_measure`, `public.service_catalog_items`): các nhóm Bốc xếp cảng (`PORT_HANDLING`), Kho bãi (`WAREHOUSING`), Vận chuyển (`TRANSPORT`) cùng đơn vị `CONTAINER`, `TAN`, `CHUYEN`, `NGAY_LUU_KHO`.
- **Quy trình phê duyệt mặc định** (`public.workflow_definitions`):
  - `Contract`: Quản lý Kinh doanh → Quản lý Pháp chế → Ban Giám đốc.
  - `Addendum`: Quản lý Pháp chế → Ban Giám đốc.
  - `PriceList`: Quản lý Kinh doanh → Ban Giám đốc.
  - `PaymentStatement`: Quản lý Kế toán (`TCKT`) → Ban Giám đốc (`BGD`).
- **File CSV sản lượng mẫu (TASK-79)**: [docs/sprint-3/production-import-sample.csv](./docs/sprint-3/production-import-sample.csv) (hoặc tải trực tiếp từ API `GET /api/v1/production/records/csv-template`).

### 5.5. Chạy Frontend React & Kiểm tra Clone sạch trên máy khác

#### Chạy Frontend React
Với Node.js 20.19+ hoặc 22.12+, chạy giao diện trong terminal riêng:
```powershell
cd src\Web
npm install
npm run dev
```
Mở [http://localhost:5173](http://localhost:5173). Chi tiết cấu hình và build tại [src/Web/README.md](./src/Web/README.md).

#### Checklist kiểm tra khi Clone sạch trên một máy khác
```bash
git clone https://github.com/Duong-Dung/QTKD_PRJ.git
cd QTKD_PRJ
docker compose up -d --build
# Đợi container api khởi động, sau đó kiểm tra:
curl http://localhost:5210/health
# Chạy Frontend ở terminal riêng:
cd src/Web && npm ci && npm run dev
```

---

### 5.5. Quy trình làm việc với Git (Dành cho thành viên nhóm)
1. Cập nhật nhánh `develop` mới nhất:
   ```bash
   git checkout develop
   git pull origin develop
   ```
2. Tạo nhánh tính năng mới theo quy ước:
   ```bash
   git checkout -b feature/<tên-module>-<mô-tả-ngắn>
   ```
   *Ví dụ:* `feature/contract-state-machine`, `feature/pricing-exclude-constraint`.
3. Commit tuân thủ chuẩn **Conventional Commits**:
   ```bash
   git commit -m "feat(<module>): <mô tả ngắn> [Mã task]"
   ```
4. Đẩy nhánh lên GitHub và tạo **Pull Request** vào nhánh `develop`:
   ```bash
   git push -u origin feature/<tên-module>-<mô-tả-ngắn>
   ```
5. Đọc chi tiết quy ước tại [CONTRIBUTING.md](./CONTRIBUTING.md).

---

## 📜 6. Giấy phép & Thông tin Đồ án
- Đồ án phục vụ mục đích học tập môn **Phát Triển Ứng Dụng Hệ Thống Thông Tin Hiện Đại** - Khoa CNTT, Trường ĐH KHTN TP.HCM.
- GitHub Repository: [Duong-Dung / QTKD_PRJ](https://github.com/Duong-Dung/QTKD_PRJ)
