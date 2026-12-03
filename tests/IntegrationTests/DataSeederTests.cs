using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Qtkd.Api.Persistence;
using Qtkd.BuildingBlocks.Persistence;
using Qtkd.Modules.Identity.Entities;

namespace Qtkd.IntegrationTests;

public class DataSeederTests
{
    private static QtkdDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<QtkdDbContext>();
        PostgresDbContextOptions.Configure(options, PostgresDbContextOptions.FallbackConnectionString, "public");
        return new QtkdDbContext(options.Options);
    }

    [Fact]
    public async Task SeedAsync_ShouldSeedAllMasterDataAndSampleUsers()
    {
        await using var db = CreateDbContext();

        // 1. Chạy Seeder lần 1
        await QtkdDataSeeder.SeedAsync(db);

        // 2. Kiểm tra 6 phòng ban
        var departments = await db.Departments.ToListAsync();
        Assert.Equal(6, departments.Count);
        Assert.Contains(departments, d => d.Code == "BGD" && d.Name == "Ban Giám đốc");
        Assert.Contains(departments, d => d.Code == "KD" && d.Name == "Phòng Kinh doanh");
        Assert.Contains(departments, d => d.Code == "PC" && d.Name == "Phòng Pháp chế");
        Assert.Contains(departments, d => d.Code == "KT" && d.Name == "Phòng Khai thác");
        Assert.Contains(departments, d => d.Code == "TCKT" && d.Name == "Phòng Tài chính Kế toán");
        Assert.Contains(departments, d => d.Code == "QT" && d.Name == "Phòng Quản trị hệ thống");

        // 3. Kiểm tra 4 vai trò
        var roles = await db.Roles.ToListAsync();
        Assert.Equal(4, roles.Count);
        Assert.Contains(roles, r => r.Code == "ADMIN");
        Assert.Contains(roles, r => r.Code == "DIRECTOR");
        Assert.Contains(roles, r => r.Code == "MANAGER");
        Assert.Contains(roles, r => r.Code == "STAFF");

        // 4. Kiểm tra danh mục quyền hạn
        var permissions = await db.Permissions.ToListAsync();
        Assert.True(permissions.Count >= 20);
        Assert.Contains(permissions, p => p.Code == "contract.create");
        Assert.Contains(permissions, p => p.Code == "contract.approve");
        Assert.Contains(permissions, p => p.Code == "workflow.approve");

        // 5. Kiểm tra người dùng mẫu và băm mật khẩu (bao gồm >= 2 Manager Kinh doanh theo TASK-42)
        var users = await db.Users
            .Include(u => u.Department)
            .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role)
            .ToListAsync();

        Assert.True(users.Count >= 8);

        var admin = users.FirstOrDefault(u => u.Username == "admin");
        Assert.NotNull(admin);
        Assert.Equal("admin@qtkd.com", admin.Email);
        Assert.Equal("QT", admin.Department?.Code);
        Assert.True(BCrypt.Net.BCrypt.EnhancedVerify(QtkdDataSeeder.DefaultPassword, admin.PasswordHash));
        Assert.False(BCrypt.Net.BCrypt.EnhancedVerify("WrongPassword", admin.PasswordHash));

        var kdManagers = users
            .Where(u => u.Department?.Code == "KD" && u.UserRoles.Any(ur => ur.Role?.Code == "MANAGER"))
            .Select(u => u.Username)
            .ToList();
        Assert.True(kdManagers.Count >= 2);
        Assert.Contains("tp_kinhdoanh", kdManagers);
        Assert.Contains("tp_kinhdoanh_2", kdManagers);

        var pcApprovers = users
            .Where(u => u.Department?.Code == "PC" && u.UserRoles.Any(ur => ur.Role?.Code == "MANAGER"))
            .ToList();
        Assert.NotEmpty(pcApprovers);

        var giamdoc = users.FirstOrDefault(u => u.Username == "giamdoc");
        Assert.NotNull(giamdoc);
        Assert.Equal("BGD", giamdoc.Department?.Code);
        Assert.Contains(giamdoc.UserRoles, ur => ur.Role?.Code == "DIRECTOR");

        var nvKinhDoanh = users.FirstOrDefault(u => u.Username == "nv_kinhdoanh");
        Assert.NotNull(nvKinhDoanh);
        Assert.Equal("KD", nvKinhDoanh.Department?.Code);

        // 6. Kiểm tra khách hàng mẫu
        var customers = await db.Customers.ToListAsync();
        Assert.True(customers.Count >= 2);
        Assert.Contains(customers, c => c.Code == "CUST-0001");
        Assert.Contains(customers, c => c.Code == "CUST-0002");

        // 7. Kiểm tra workflow mẫu 3 bước theo TASK-42: Kinh doanh (quản lý) -> Pháp chế -> Ban Giám đốc
        var workflow = await db.WorkflowDefinitions
            .Include(w => w.Steps)
            .FirstOrDefaultAsync(w => w.Code == "CONTRACT_APPROVAL" && w.Version == 1);
        Assert.NotNull(workflow);
        Assert.True(workflow.IsActive);

        var orderedSteps = workflow.Steps.OrderBy(s => s.StepOrder).ToList();
        Assert.Equal(3, orderedSteps.Count);

        var rolesByCode = roles.ToDictionary(r => r.Code, r => r.Id);
        var deptsByCode = departments.ToDictionary(d => d.Code, d => d.Id);

        Assert.Equal(1, orderedSteps[0].StepOrder);
        Assert.Equal(Qtkd.Modules.Workflow.Entities.AssigneeType.RoleInDepartment, orderedSteps[0].AssigneeType);
        Assert.Equal(rolesByCode["MANAGER"], orderedSteps[0].AssigneeRoleId);
        Assert.Equal(deptsByCode["KD"], orderedSteps[0].AssigneeDepartmentId);

        Assert.Equal(2, orderedSteps[1].StepOrder);
        Assert.Equal(Qtkd.Modules.Workflow.Entities.AssigneeType.RoleInDepartment, orderedSteps[1].AssigneeType);
        Assert.Equal(rolesByCode["MANAGER"], orderedSteps[1].AssigneeRoleId);
        Assert.Equal(deptsByCode["PC"], orderedSteps[1].AssigneeDepartmentId);

        Assert.Equal(3, orderedSteps[2].StepOrder);
        Assert.Equal(Qtkd.Modules.Workflow.Entities.AssigneeType.RoleInDepartment, orderedSteps[2].AssigneeType);
        Assert.Equal(rolesByCode["DIRECTOR"], orderedSteps[2].AssigneeRoleId);
        Assert.Equal(deptsByCode["BGD"], orderedSteps[2].AssigneeDepartmentId);

        // 8. Kiểm tra tính Idempotent (chạy lại không ném lỗi trùng khóa và không nhân đôi dữ liệu)
        await QtkdDataSeeder.SeedAsync(db);
        Assert.Equal(6, await db.Departments.CountAsync());
        Assert.Equal(3, await db.WorkflowStepDefinitions.CountAsync(s => s.DefinitionId == workflow.Id));
    }
}
