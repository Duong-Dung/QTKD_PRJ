using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Qtkd.Api.Persistence;
using Qtkd.Modules.Identity.DTOs;
using Qtkd.Modules.Identity.Entities;
using Qtkd.Modules.Identity.Persistence;
using Qtkd.Modules.Identity.Services;

namespace Qtkd.IntegrationTests;

/// <summary>
/// Factory riêng cho TASK-39: seed dữ liệu Identity trực tiếp bằng <see cref="IdentityDbContext"/>
/// để tránh xung đột composite key <see cref="UserRole"/> giữa 2 DbContext trên EF Core 10 InMemory.
/// </summary>
public sealed class Task39IdentityWebApplicationFactory : QtkdWebApplicationFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting("Database:SeedOnStartup", "false");
    }

    public async Task EnsureIdentitySeededAsync()
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        if (await db.Users.AnyAsync(u => u.Username == "admin"))
        {
            return;
        }

        db.Departments.AddRange(
            new Department { Id = QtkdDataSeeder.Ids.DeptQuanTriHeThong, Code = "QT", Name = "Phòng Quản trị hệ thống", IsActive = true },
            new Department { Id = QtkdDataSeeder.Ids.DeptKinhDoanh, Code = "KD", Name = "Phòng Kinh doanh", IsActive = true },
            new Department { Id = QtkdDataSeeder.Ids.DeptPhapChe, Code = "PC", Name = "Phòng Pháp chế", IsActive = true });

        var roleAdmin = new Role { Id = QtkdDataSeeder.Ids.RoleAdmin, Code = "ADMIN", Name = "Quản trị viên hệ thống" };
        var roleStaff = new Role { Id = QtkdDataSeeder.Ids.RoleStaff, Code = "STAFF", Name = "Nhân viên" };
        var roleManager = new Role { Id = QtkdDataSeeder.Ids.RoleManager, Code = "MANAGER", Name = "Trưởng phòng" };
        db.Roles.AddRange(roleAdmin, roleStaff, roleManager);

        var permUserManage = new Permission { Id = Guid.CreateVersion7(), Code = "user.manage", Description = "Quản trị người dùng", Module = "Identity" };
        db.Permissions.Add(permUserManage);
        db.RolePermissions.Add(new RolePermission { RoleId = roleAdmin.Id, PermissionId = permUserManage.Id });

        var admin = new User
        {
            Id = QtkdDataSeeder.Ids.UserAdmin,
            Username = "admin",
            Email = "admin@qtkd.com",
            FullName = "Nguyễn Quản Trị",
            PasswordHash = BCrypt.Net.BCrypt.EnhancedHashPassword(QtkdDataSeeder.DefaultPassword, 11),
            DepartmentId = QtkdDataSeeder.Ids.DeptQuanTriHeThong,
            IsActive = true
        };
        db.Users.Add(admin);
        db.UserRoles.Add(new UserRole { UserId = admin.Id, RoleId = roleAdmin.Id });
        await db.SaveChangesAsync();
    }
}

/// <summary>
/// TASK-39: Kiểm thử tích hợp API Quản trị người dùng & Luồng khóa/mở khóa đăng nhập.
/// </summary>
[Trait("Task", "39")]
public class UserManagementTask39ApiTests(Task39IdentityWebApplicationFactory factory)
    : IClassFixture<Task39IdentityWebApplicationFactory>
{
    private HttpClient CreateClientWithRole(string roleCode, params string[] permissions)
    {
        var client = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();

        var user = new User
        {
            Id = Guid.NewGuid(),
            Username = $"task39_{roleCode.ToLowerInvariant()}"
        };

        var token = jwt.GenerateAccessToken(user, [roleCode], permissions);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    [Theory]
    [InlineData("STAFF", "contract.submit")]
    [InlineData("MANAGER", "workflow.approve")]
    [InlineData("DIRECTOR", "workflow.approve")]
    public async Task NonAdminUsers_CallingUserManagementMutatingEndpoints_ShouldReturn403Forbidden(
        string roleCode,
        string permission)
    {
        // Arrange
        using var client = CreateClientWithRole(roleCode, permission);
        var targetUserId = QtkdDataSeeder.Ids.UserNvKinhDoanh;

        // Act & Assert: Tạo user -> 403
        var createResp = await client.PostAsJsonAsync("/api/v1/identity/users", new CreateUserRequest
        {
            Username = "unauthorized_create_" + Guid.NewGuid().ToString("N")[..8],
            FullName = "Unauthorized",
            Email = "unauth@qtkd.com",
            DepartmentId = QtkdDataSeeder.Ids.DeptKinhDoanh,
            RoleCodes = ["STAFF"]
        });
        Assert.Equal(HttpStatusCode.Forbidden, createResp.StatusCode);

        // Act & Assert: Khóa/mở khóa -> 403
        var statusResp = await client.PutAsJsonAsync($"/api/v1/identity/users/{targetUserId}/status", new UpdateUserStatusRequest
        {
            IsActive = false,
            Reason = "Test"
        });
        Assert.Equal(HttpStatusCode.Forbidden, statusResp.StatusCode);

        // Act & Assert: Đổi phòng ban -> 403
        var deptResp = await client.PutAsJsonAsync($"/api/v1/identity/users/{targetUserId}/department", new ChangeDepartmentRequest
        {
            DepartmentId = QtkdDataSeeder.Ids.DeptPhapChe
        });
        Assert.Equal(HttpStatusCode.Forbidden, deptResp.StatusCode);

        // Act & Assert: Đồng bộ vai trò -> 403
        var syncRolesResp = await client.PutAsJsonAsync($"/api/v1/identity/users/{targetUserId}/roles", new UpdateUserRolesRequest
        {
            RoleCodes = ["MANAGER"]
        });
        Assert.Equal(HttpStatusCode.Forbidden, syncRolesResp.StatusCode);

        // Act & Assert: Gán thêm vai trò -> 403
        var assignRoleResp = await client.PostAsJsonAsync($"/api/v1/identity/users/{targetUserId}/roles", new AssignRoleRequest
        {
            RoleCode = "MANAGER"
        });
        Assert.Equal(HttpStatusCode.Forbidden, assignRoleResp.StatusCode);

        // Act & Assert: Gỡ vai trò -> 403
        var removeRoleResp = await client.DeleteAsync($"/api/v1/identity/users/{targetUserId}/roles/STAFF");
        Assert.Equal(HttpStatusCode.Forbidden, removeRoleResp.StatusCode);
    }

    [Fact]
    public async Task StaffUser_CallingGetUsersList_ShouldReturn403Forbidden()
    {
        using var client = CreateClientWithRole("STAFF", "contract.read");
        var response = await client.GetAsync("/api/v1/identity/users");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task LockedUser_CannotLoginOrRefresh_AndUnlockedUser_CanLoginAgain()
    {
        await factory.EnsureIdentitySeededAsync();

        // 1. Admin đăng nhập thật để lấy token
        using var adminClient = factory.CreateClient();
        var adminLoginResp = await adminClient.PostAsJsonAsync("/api/v1/identity/login", new LoginRequest
        {
            Username = "admin",
            Password = QtkdDataSeeder.DefaultPassword
        });
        Assert.Equal(HttpStatusCode.OK, adminLoginResp.StatusCode);
        var adminAuth = (await adminLoginResp.Content.ReadFromJsonAsync<LoginResponse>())!;
        adminClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminAuth.AccessToken);

        // 2. Admin tạo tài khoản mới với mật khẩu tạm
        var username = "t39_user_" + Guid.NewGuid().ToString("N")[..8];
        const string tempPassword = "TempPassword@2026";
        var createResp = await adminClient.PostAsJsonAsync("/api/v1/identity/users", new CreateUserRequest
        {
            Username = username,
            FullName = "Người dùng kiểm thử TASK-39",
            Email = $"{username}@qtkd.com",
            TemporaryPassword = tempPassword,
            DepartmentId = QtkdDataSeeder.Ids.DeptKinhDoanh,
            RoleCodes = ["STAFF"]
        });
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        var createdUser = (await createResp.Content.ReadFromJsonAsync<UserDto>())!;
        Assert.True(createdUser.IsActive);

        // 3. Người dùng mới đăng nhập thành công trước khi bị khóa
        using var anonClient = factory.CreateClient();
        var initialLoginResp = await anonClient.PostAsJsonAsync("/api/v1/identity/login", new LoginRequest
        {
            Username = username,
            Password = tempPassword
        });
        Assert.Equal(HttpStatusCode.OK, initialLoginResp.StatusCode);
        var initialAuth = (await initialLoginResp.Content.ReadFromJsonAsync<LoginResponse>())!;
        Assert.False(string.IsNullOrWhiteSpace(initialAuth.RefreshToken));

        // 4. Admin khóa tài khoản này
        var lockResp = await adminClient.PutAsJsonAsync($"/api/v1/identity/users/{createdUser.Id}/status", new UpdateUserStatusRequest
        {
            IsActive = false,
            Reason = "Khóa kiểm thử TASK-39"
        });
        Assert.Equal(HttpStatusCode.OK, lockResp.StatusCode);
        var lockedUser = (await lockResp.Content.ReadFromJsonAsync<UserDto>())!;
        Assert.False(lockedUser.IsActive);

        // 5. Người bị khóa không đăng nhập được (403 Forbidden) và không refresh token được (401 Unauthorized)
        var lockedLoginResp = await anonClient.PostAsJsonAsync("/api/v1/identity/login", new LoginRequest
        {
            Username = username,
            Password = tempPassword
        });
        Assert.Equal(HttpStatusCode.Forbidden, lockedLoginResp.StatusCode);

        var lockedRefreshResp = await anonClient.PostAsJsonAsync("/api/v1/identity/refresh-token", new RefreshTokenRequest
        {
            RefreshToken = initialAuth.RefreshToken
        });
        Assert.Equal(HttpStatusCode.Unauthorized, lockedRefreshResp.StatusCode);

        // 6. Admin mở khóa lại tài khoản
        var unlockResp = await adminClient.PutAsJsonAsync($"/api/v1/identity/users/{createdUser.Id}/status", new UpdateUserStatusRequest
        {
            IsActive = true,
            Reason = "Mở khóa kiểm thử TASK-39"
        });
        Assert.Equal(HttpStatusCode.OK, unlockResp.StatusCode);
        var unlockedUser = (await unlockResp.Content.ReadFromJsonAsync<UserDto>())!;
        Assert.True(unlockedUser.IsActive);

        // 7. Người được mở khóa đăng nhập lại thành công (200 OK)
        var reloginResp = await anonClient.PostAsJsonAsync("/api/v1/identity/login", new LoginRequest
        {
            Username = username,
            Password = tempPassword
        });
        Assert.Equal(HttpStatusCode.OK, reloginResp.StatusCode);
        var reloginAuth = (await reloginResp.Content.ReadFromJsonAsync<LoginResponse>())!;
        Assert.Equal(username, reloginAuth.User.Username);
    }

    [Fact]
    public async Task Admin_SelfLock_ShouldReturn409Conflict()
    {
        await factory.EnsureIdentitySeededAsync();

        using var adminClient = factory.CreateClient();
        var loginResp = await adminClient.PostAsJsonAsync("/api/v1/identity/login", new LoginRequest
        {
            Username = "admin",
            Password = QtkdDataSeeder.DefaultPassword
        });
        var auth = (await loginResp.Content.ReadFromJsonAsync<LoginResponse>())!;
        adminClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);

        var selfLockResp = await adminClient.PutAsJsonAsync($"/api/v1/identity/users/{auth.User.Id}/status", new UpdateUserStatusRequest
        {
            IsActive = false,
            Reason = "Self-lock attempt"
        });

        Assert.Equal(HttpStatusCode.Conflict, selfLockResp.StatusCode);
    }
}
