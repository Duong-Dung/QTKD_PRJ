# Review TASK-43 — 03/12/2026

Review tiếp phần triển khai trên `feature/task-43-workflow-api`; không viết lại service, không sửa Frontend, không tạo migration mới.

## Môi trường và kết quả

PostgreSQL **18.6** thật trên Windows, cụm test riêng tại loopback port 55443. Fixture tạo database `qtkd_task43_test_<UUID>`, chạy toàn bộ migration hiện có và seed Development, gọi API qua ASP.NET TestServer. Khi kết thúc fixture chỉ xóa database ngẫu nhiên do chính nó tạo. Không sử dụng database của nhóm.

| Nhóm | Test | Kết quả |
|---|---|---|
| PostgreSQL thật | `WorkflowConfigurationPostgresTests` | 10/10 đạt |
| HTTP + EF InMemory | `WorkflowConfigurationApiTests` | 42/42 đạt |
| Service + EF InMemory, giả lập exception DB | `WorkflowConfigurationServiceTests` | 3/3 đạt; không phải kiểm chứng constraint/rollback thật |
| Metadata EF/Npgsql, không kết nối DB | `WorkflowSchemaUnitTests`, `WorkflowSchemaTests` | 5 + 3 đạt |
| Toàn solution, bao gồm các nhóm trên | Unit 203 + integration 98 | 301/301 đạt, không skip khi bật PostgreSQL |

Mười test PostgreSQL thật:

1. `Migrations_ApplyCleanly_AndLiveWorkflowSchemaMatchesModel`: chạy migration từ database trống; không còn migration/model change pending; đối chiếu cột, kiểu, nullability, index, predicate, CHECK và FK của sáu bảng Workflow với model EF.
2. `UpdateActiveDefinition_IsAtomic_AndPreservesRunningInstanceAndOldSteps`: sửa bản Active, thêm/xóa/đổi thứ tự bước; chỉ một bản Active; instance đang chạy và step cũ giữ nguyên tham chiếu; sửa lại bản cũ trả 409.
3. `FailedSecondSave_RollsBackDeactivation_AndAllNewRows`: interceptor đổi assignee thành user không tồn tại ngay trước INSERT để PostgreSQL thực sự phát sinh FK violation ở lần SaveChanges thứ hai. API trả 409; transaction khôi phục bản cũ Active, không lưu phiên bản mới.
4. `ConcurrentCreates_SameEntityType_OnlyOneActiveAndLoserReturns409`: hai HTTP request qua precheck rồi đồng thời ghi; partial unique index chỉ cho một bản Active, request thua nhận 409.
5. `ConcurrentCreates_SameCode_UniqueCodeVersionReturns409`: hai request đồng thời cùng code/version, một 201 và một 409; chỉ một dòng được lưu.
6. `ConcurrentUpdates_SameVersion_XminPreventsLostUpdate`: hai request cùng đọc một phiên bản rồi đồng thời UPDATE; một 200, một 409 từ optimistic concurrency `xmin`; chỉ có version 1 và 2.
7. `DatabaseConstraints_RejectInvalidRowsWithoutApiPrechecks`: SQL trực tiếp kiểm chứng unique code/version, unique Active, unique thứ tự bước, CHECK version và CHECK cấu hình assignee; không dựa vào validation của service.
8. `CountAssignees_UsesRealIdentityJoins_AndGetWarnsAfterPersonnelChange`: truy vấn Role + Department thật, loại user khóa; chặn lưu nhóm rỗng, lưu khi có nhân sự, rồi khóa nhân sự để kiểm tra count=0 và warnings trên GET danh sách/chi tiết.
9. `HttpContract_Enforces401_403_400_404_AndReturnsDefinitionList`: HTTP auth, quyền, validation mã quá 50 ký tự, not-found và danh sách.
10. `MissingAssignees_PostAndPut_ActiveAndInactive_Return400WithoutAnyWrites`: kiểm tra tám tổ hợp POST/PUT × active/inactive × User/Role + Department với nhiều bước thiếu người duyệt, trả 400 nêu rõ từng bước và không ghi definition/bước/version; kiểm tra riêng PUT không làm thay đổi Active, xmin và UpdatedAt của bản Active hiện tại.

Các test đồng thời dùng barrier trước SaveChanges để buộc hai request vượt qua precheck trước khi ghi, không dựa vào thời gian sleep. Interceptor chỉ được đăng ký trong fixture test.

## Chạy lại

Trỏ biến sau đến PostgreSQL test với user có quyền CREATE DATABASE; fixture luôn thay database bằng tên ngẫu nhiên của nó. Không in connection string vào log.

```powershell
$env:TASK43_POSTGRES_CONNECTION = 'Host=127.0.0.1;Port=55443;Username=task43_test;Database=postgres'
dotnet test --no-restore --filter 'Database=PostgreSQL'
dotnet test --no-restore
dotnet build --no-restore
```

Không có biến `TASK43_POSTGRES_CONNECTION` thì mười test PostgreSQL được đánh dấu skip rõ ràng, không tự chuyển sang InMemory. PostgreSQL 16 trong Docker Compose chưa được chạy ở review này; Docker daemon không hoạt động.

## EF Core và endpoint info

Nguyên nhân MSB3277: API có EF Design 10.0.14 và Relational 10.0.14; integration test không nhận dependency Design private, nên Npgsql 10.0.3 kéo Relational tối thiểu 10.0.4 trong khi EF Core/InMemory là 10.0.14. Ghim trực tiếp `Microsoft.EntityFrameworkCore.Relational` 10.0.14 trong project integration test là thay đổi hẹp, giữ nguyên Npgsql và dependency của các module. Build sau restore không còn MSB3277. Không cần nâng provider hay hạ EF Core toàn solution.

Restore trong sandbox dùng config tạm không có nguồn mạng và các package đã có trong cache; APPDATA tạm tránh đọc NuGet.Config tài khoản bị chặn quyền. Không sửa NuGet.Config của người dùng.

`/api/v1/workflow/info` trước đây liệt kê submit/inbox/approve/reject chưa triển khai. Đã sửa thành sáu operation thực tế của TASK-43, gồm `/info`. Test `ModuleInfo_OnlyAdvertisesImplementedEndpoints` đối chiếu từng method/path với Swagger. Không thay đổi hành vi public của `/info`.

## Phối hợp TASK-44

Chi tiết được ghi trong `task38-44-ui-api-contract.md`:

- Form tạo mã đang cho 100 ký tự, API và DB là 50; cần chỉnh form về 50.
- Đã đồng bộ quy tắc Sprint 2: POST/PUT trả 400 nếu bất kỳ bước nào có `count=0`, kể cả inactive. Giữ nguyên việc chặn lưu của UI; backend kiểm tra lại và nêu rõ số thứ tự/tên các bước thiếu người duyệt trong `detail` và `errors`.
- Bổ sung type/hiển thị `warnings` và cách tải lại sau lỗi 409 do phiên bản thay đổi.
- ID/version mới từ PUT đã được UI dùng qua `saved`, không cần tự tăng version.
- Đính chính nhận định review trước: form hiện đã khóa code/entityType khi sửa, phù hợp backend.

Không phát hiện lỗi transaction/unique/concurrency trong service qua các ca PostgreSQL đã chạy. Sau lượt review ban đầu, đã sửa riêng validation trong `WorkflowConfigurationService` để chặn count=0 trước mọi thao tác ghi theo yêu cầu Sprint 2 đã chốt; API đếm người và warnings ở GET giữ nguyên. Các test transaction, concurrency, versioning và phân quyền tiếp tục đạt. Không sửa entities, DbContext, EF configurations, migrations hoặc Frontend.
