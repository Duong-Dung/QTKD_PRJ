using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Identity.Controllers;
using Qtkd.Modules.Identity.DTOs;
using Qtkd.Modules.Identity.Entities;
using Qtkd.Modules.Identity.Persistence;
using Qtkd.Modules.Identity.Services;
using Xunit;

namespace Qtkd.UnitTests;

public class UserManagementUnitTests
{
    private readonly PasswordHasher _passwordHasher = new();

    private static IdentityDbContext CreateInMemoryContext()
    {
        var options = new DbContextOptionsBuilder<IdentityDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;
        return new IdentityDbContext(options);
    }

    private static async Task SeedRolesAndDepartmentsAsync(IdentityDbContext context)
    {
        var deptSales = new Department
        {
            Id = Guid.Parse("11111111-1111-1111-1111-111111111111"),
            Code = "SALES",
            Name = "Phòng Kinh doanh",
            IsActive = true
        };
        var deptIt = new Department
        {
            Id = Guid.Parse("22222222-2222-2222-2222-222222222222"),
            Code = "IT",
            Name = "Phòng Công nghệ thông tin",
            IsActive = true
        };
        context.Departments.AddRange(deptSales, deptIt);

        var adminRole = new Role
        {
            Id = Guid.NewGuid(),
            Code = "ADMIN",
            Name = "Quản trị hệ thống"
        };
        var staffRole = new Role
        {
            Id = Guid.NewGuid(),
            Code = "SALES_STAFF",
            Name = "Nhân viên kinh doanh"
        };
        var managerRole = new Role
        {
            Id = Guid.NewGuid(),
            Code = "SALES_MANAGER",
            Name = "Trưởng phòng kinh doanh"
        };
        context.Roles.AddRange(adminRole, staffRole, managerRole);

        await context.SaveChangesAsync();
    }

    [Fact]
    public async Task CreateUser_WithValidData_ShouldCreateUserAndHashTemporaryPasswordWithBcrypt()
    {
        // Arrange
        using var context = CreateInMemoryContext();
        await SeedRolesAndDepartmentsAsync(context);
        var userService = new UserService(context, _passwordHasher, NullLogger<UserService>.Instance);
        var adminId = Guid.NewGuid();

        var request = new CreateUserRequest
        {
            Username = "nv_sales01",
            FullName = "Nguyễn Văn Sales",
            Email = "nv_sales01@company.com",
            Phone = "0901234567",
            TemporaryPassword = "TempPassword123!",
            DepartmentId = Guid.Parse("11111111-1111-1111-1111-111111111111"),
            RoleCodes = new List<string> { "SALES_STAFF" }
        };

        // Act
        var result = await userService.CreateUserAsync(request, adminId);

        // Assert
        Assert.NotNull(result);
        Assert.Equal("nv_sales01", result.Username);
        Assert.Equal("Nguyễn Văn Sales", result.FullName);
        Assert.True(result.IsActive);
        Assert.Contains("SALES_STAFF", result.Roles);

        var userInDb = await context.Users.Include(u => u.UserRoles).FirstOrDefaultAsync(u => u.Username == "nv_sales01");
        Assert.NotNull(userInDb);
        Assert.StartsWith("$2", userInDb.PasswordHash);
        Assert.True(_passwordHasher.VerifyPassword("TempPassword123!", userInDb.PasswordHash));
        Assert.False(_passwordHasher.VerifyPassword("WrongPassword!", userInDb.PasswordHash));
    }

    [Fact]
    public async Task CreateUser_WithDuplicateUsernameOrEmail_ShouldThrowConflictException()
    {
        // Arrange
        using var context = CreateInMemoryContext();
        await SeedRolesAndDepartmentsAsync(context);
        var userService = new UserService(context, _passwordHasher, NullLogger<UserService>.Instance);
        var adminId = Guid.NewGuid();

        var request1 = new CreateUserRequest
        {
            Username = "duplicate_user",
            FullName = "User 1",
            Email = "duplicate@company.com",
            TemporaryPassword = "Password123!",
            DepartmentId = Guid.Parse("11111111-1111-1111-1111-111111111111"),
            RoleCodes = new List<string> { "SALES_STAFF" }
        };
        await userService.CreateUserAsync(request1, adminId);

        var requestDuplicateUsername = new CreateUserRequest
        {
            Username = "DUPLICATE_USER", // case-insensitive duplicate check
            FullName = "User 2",
            Email = "other@company.com",
            DepartmentId = Guid.Parse("11111111-1111-1111-1111-111111111111"),
            TemporaryPassword = "Password123!"
        };

        var requestDuplicateEmail = new CreateUserRequest
        {
            Username = "user3",
            FullName = "User 3",
            Email = "duplicate@company.com",
            DepartmentId = Guid.Parse("11111111-1111-1111-1111-111111111111"),
            TemporaryPassword = "Password123!"
        };

        // Act & Assert
        await Assert.ThrowsAsync<ConflictException>(() => userService.CreateUserAsync(requestDuplicateUsername, adminId));
        await Assert.ThrowsAsync<ConflictException>(() => userService.CreateUserAsync(requestDuplicateEmail, adminId));
    }

    [Fact]
    public async Task UpdateUserStatus_SelfLock_ShouldThrowConflictException()
    {
        // Arrange
        using var context = CreateInMemoryContext();
        await SeedRolesAndDepartmentsAsync(context);
        var adminId = Guid.NewGuid();
        var admin = new User
        {
            Id = adminId,
            Username = "admin",
            FullName = "Administrator",
            Email = "admin@company.com",
            PasswordHash = _passwordHasher.HashPassword("Password123!"),
            DepartmentId = Guid.Parse("11111111-1111-1111-1111-111111111111"),
            IsActive = true
        };
        context.Users.Add(admin);
        await context.SaveChangesAsync();

        var userService = new UserService(context, _passwordHasher, NullLogger<UserService>.Instance);

        // Act & Assert (caller admin attempts to lock their own account)
        var exception = await Assert.ThrowsAsync<ConflictException>(() =>
            userService.UpdateUserStatusAsync(adminId, new UpdateUserStatusRequest { IsActive = false, Reason = "Self test" }, adminId));

        Assert.Contains("Không thể tự khóa tài khoản", exception.Message);
    }

    [Fact]
    public async Task UpdateUserStatus_LockUser_ShouldRevokeAllRefreshTokens()
    {
        // Arrange
        using var context = CreateInMemoryContext();
        await SeedRolesAndDepartmentsAsync(context);
        var adminId = Guid.NewGuid();
        var targetUserId = Guid.NewGuid();

        var targetUser = new User
        {
            Id = targetUserId,
            Username = "employee1",
            FullName = "Nhân viên 1",
            Email = "emp1@company.com",
            PasswordHash = _passwordHasher.HashPassword("Password123!"),
            DepartmentId = Guid.Parse("11111111-1111-1111-1111-111111111111"),
            IsActive = true
        };
        context.Users.Add(targetUser);

        // Add active refresh tokens for the user
        var token1 = new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = targetUserId,
            TokenHash = "token_hash_1",
            ExpiresAt = DateTimeOffset.UtcNow.AddDays(7)
        };
        var token2 = new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = targetUserId,
            TokenHash = "token_hash_2",
            ExpiresAt = DateTimeOffset.UtcNow.AddDays(5)
        };
        context.RefreshTokens.AddRange(token1, token2);
        await context.SaveChangesAsync();

        var userService = new UserService(context, _passwordHasher, NullLogger<UserService>.Instance);

        // Act
        var result = await userService.UpdateUserStatusAsync(targetUserId, new UpdateUserStatusRequest
        {
            IsActive = false,
            Reason = "Tạm khóa do vi phạm quy chế"
        }, adminId);

        // Assert
        Assert.False(result.IsActive);
        var tokensInDb = await context.RefreshTokens.Where(t => t.UserId == targetUserId).ToListAsync();
        Assert.All(tokensInDb, t => Assert.NotNull(t.RevokedAt));
    }

    [Fact]
    public async Task ChangeDepartment_ShouldUpdateDepartmentSuccessfully()
    {
        // Arrange
        using var context = CreateInMemoryContext();
        await SeedRolesAndDepartmentsAsync(context);
        var userService = new UserService(context, _passwordHasher, NullLogger<UserService>.Instance);
        var adminId = Guid.NewGuid();

        var user = new User
        {
            Id = Guid.NewGuid(),
            Username = "staff_transfer",
            FullName = "Nhân viên chuyển phòng",
            Email = "transfer@company.com",
            PasswordHash = _passwordHasher.HashPassword("Password123!"),
            DepartmentId = Guid.Parse("11111111-1111-1111-1111-111111111111"), // SALES
            IsActive = true
        };
        context.Users.Add(user);
        await context.SaveChangesAsync();

        // Act
        var newDeptId = Guid.Parse("22222222-2222-2222-2222-222222222222"); // IT
        var result = await userService.ChangeDepartmentAsync(user.Id, new ChangeDepartmentRequest { DepartmentId = newDeptId }, adminId);

        // Assert
        Assert.NotNull(result.Department);
        Assert.Equal(newDeptId, result.Department.Id);
        Assert.Equal("Phòng Công nghệ thông tin", result.Department.Name);
    }

    [Fact]
    public async Task UpdateRoles_ShouldSyncUserRolesProperly()
    {
        // Arrange
        using var context = CreateInMemoryContext();
        await SeedRolesAndDepartmentsAsync(context);
        var userService = new UserService(context, _passwordHasher, NullLogger<UserService>.Instance);
        var adminId = Guid.NewGuid();

        var user = new User
        {
            Id = Guid.NewGuid(),
            Username = "staff_roles",
            FullName = "Nhân viên gán vai trò",
            Email = "roles@company.com",
            DepartmentId = Guid.Parse("11111111-1111-1111-1111-111111111111"),
            PasswordHash = _passwordHasher.HashPassword("Password123!"),
            IsActive = true
        };
        context.Users.Add(user);
        await context.SaveChangesAsync();

        // Act 1: Assign SALES_STAFF
        var result1 = await userService.AssignRoleAsync(user.Id, "SALES_STAFF", adminId);
        Assert.Contains("SALES_STAFF", result1.Roles);

        // Act 2: Promote to SALES_MANAGER and remove SALES_STAFF
        var result2 = await userService.UpdateUserRolesAsync(user.Id, new UpdateUserRolesRequest
        {
            RoleCodes = new List<string> { "SALES_MANAGER" }
        }, adminId);

        // Assert
        Assert.Single(result2.Roles);
        Assert.Contains("SALES_MANAGER", result2.Roles);
        Assert.DoesNotContain("SALES_STAFF", result2.Roles);
    }

    [Fact]
    public async Task UsersController_WithoutUserManagePermission_ShouldThrowForbiddenException()
    {
        // Arrange
        using var context = CreateInMemoryContext();
        var userService = new UserService(context, _passwordHasher, NullLogger<UserService>.Instance);
        var controller = new UsersController(userService);

        // User without "users.manage" permission
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
            new(ClaimTypes.Name, "regular_user"),
            new(ClaimTypes.Role, "SALES_STAFF"),
            new("permission", "contracts.read") // No users.manage
        };
        var identity = new ClaimsIdentity(claims, "TestAuth");
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) }
        };

        // Act & Assert
        await Assert.ThrowsAsync<ForbiddenException>(() => controller.GetList(new UserFilterQuery(), CancellationToken.None));
    }

    [Fact]
    public async Task UsersController_WithUserManagePermission_ShouldSucceed()
    {
        // Arrange
        using var context = CreateInMemoryContext();
        var userService = new UserService(context, _passwordHasher, NullLogger<UserService>.Instance);
        var controller = new UsersController(userService);

        // User with "users.manage" permission
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
            new(ClaimTypes.Name, "admin_user"),
            new(ClaimTypes.Role, "ADMIN"),
            new("permission", "users.manage")
        };
        var identity = new ClaimsIdentity(claims, "TestAuth");
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) }
        };

        // Act
        var result = await controller.GetList(new UserFilterQuery(), CancellationToken.None);

        // Assert
        Assert.NotNull(result);
        Assert.IsType<OkObjectResult>(result);
    }

    [Fact]
    public async Task RemoveRole_ShouldRemoveWhenMultipleRolesExist_AndThrowWhenRemovingLastRole()
    {
        // Arrange
        using var context = CreateInMemoryContext();
        await SeedRolesAndDepartmentsAsync(context);
        var userService = new UserService(context, _passwordHasher, NullLogger<UserService>.Instance);
        var adminId = Guid.NewGuid();

        var created = await userService.CreateUserAsync(new CreateUserRequest
        {
            Username = "multi_role_user",
            FullName = "Multi Role User",
            Email = "multi@company.com",
            DepartmentId = Guid.Parse("11111111-1111-1111-1111-111111111111"),
            RoleCodes = new List<string> { "SALES_STAFF", "SALES_MANAGER" }
        }, adminId);

        // Act 1: Remove SALES_STAFF -> succeeds
        var afterRemove = await userService.RemoveRoleAsync(created.Id, "SALES_STAFF", adminId);
        Assert.Single(afterRemove.Roles);
        Assert.Contains("SALES_MANAGER", afterRemove.Roles);

        // Act 2: Attempt to remove the last remaining role -> throws ValidationAppException
        await Assert.ThrowsAsync<ValidationAppException>(() =>
            userService.RemoveRoleAsync(created.Id, "SALES_MANAGER", adminId));
    }

    [Fact]
    public async Task RemoveRole_SoleAdminSelfDemotion_ShouldThrowConflictException()
    {
        // Arrange
        using var context = CreateInMemoryContext();
        await SeedRolesAndDepartmentsAsync(context);
        var userService = new UserService(context, _passwordHasher, NullLogger<UserService>.Instance);

        var createdAdmin = await userService.CreateUserAsync(new CreateUserRequest
        {
            Username = "sole_admin",
            FullName = "Sole Admin",
            Email = "soleadmin@company.com",
            DepartmentId = Guid.Parse("22222222-2222-2222-2222-222222222222"),
            RoleCodes = new List<string> { "ADMIN", "SALES_MANAGER" }
        }, Guid.NewGuid());

        // Act & Assert: Sole admin tries to remove ADMIN role from themselves
        await Assert.ThrowsAsync<ConflictException>(() =>
            userService.RemoveRoleAsync(createdAdmin.Id, "ADMIN", createdAdmin.Id));
    }

    [Fact]
    public async Task UpdateUserStatus_UnlockUser_ShouldReactivateAccount()
    {
        // Arrange
        using var context = CreateInMemoryContext();
        await SeedRolesAndDepartmentsAsync(context);
        var userService = new UserService(context, _passwordHasher, NullLogger<UserService>.Instance);
        var adminId = Guid.NewGuid();

        var created = await userService.CreateUserAsync(new CreateUserRequest
        {
            Username = "lock_unlock_user",
            FullName = "Lock Unlock User",
            Email = "lockunlock@company.com",
            DepartmentId = Guid.Parse("11111111-1111-1111-1111-111111111111"),
            RoleCodes = new List<string> { "SALES_STAFF" }
        }, adminId);

        var locked = await userService.UpdateUserStatusAsync(created.Id, new UpdateUserStatusRequest { IsActive = false }, adminId);
        Assert.False(locked.IsActive);

        // Act
        var unlocked = await userService.UpdateUserStatusAsync(created.Id, new UpdateUserStatusRequest { IsActive = true }, adminId);

        // Assert
        Assert.True(unlocked.IsActive);
    }

    [Fact]
    public async Task UsersController_MutatingEndpoints_WithoutUserManagePermission_ShouldThrowForbiddenException()
    {
        // Arrange
        using var context = CreateInMemoryContext();
        var userService = new UserService(context, _passwordHasher, NullLogger<UserService>.Instance);
        var controller = new UsersController(userService);

        // Manager who can view users, but does NOT have users.manage / user.manage / ADMIN
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
            new(ClaimTypes.Name, "sales_manager"),
            new(ClaimTypes.Role, "MANAGER"),
            new("permission", "users.view")
        };
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "TestAuth")) }
        };

        var targetId = Guid.NewGuid();

        // Act & Assert: Can view list, but all mutating endpoints throw ForbiddenException (403)
        await Assert.ThrowsAsync<ForbiddenException>(() => controller.Create(new CreateUserRequest(), CancellationToken.None));
        await Assert.ThrowsAsync<ForbiddenException>(() => controller.UpdateStatus(targetId, new UpdateUserStatusRequest(), CancellationToken.None));
        await Assert.ThrowsAsync<ForbiddenException>(() => controller.ChangeDepartment(targetId, new ChangeDepartmentRequest(), CancellationToken.None));
        await Assert.ThrowsAsync<ForbiddenException>(() => controller.UpdateRoles(targetId, new UpdateUserRolesRequest(), CancellationToken.None));
        await Assert.ThrowsAsync<ForbiddenException>(() => controller.AssignRole(targetId, new AssignRoleRequest(), CancellationToken.None));
        await Assert.ThrowsAsync<ForbiddenException>(() => controller.RemoveRole(targetId, "SALES_STAFF", CancellationToken.None));
    }
}
