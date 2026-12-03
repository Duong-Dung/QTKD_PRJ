using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.BuildingBlocks.Workflow;
using Qtkd.Modules.Identity.Entities;
using Qtkd.Modules.Identity.Persistence;
using Qtkd.Modules.Identity.Services;
using Qtkd.Modules.Workflow.Entities;
using Qtkd.Modules.Workflow.Persistence;
using Qtkd.Modules.Workflow.Services;
using Xunit;

namespace Qtkd.UnitTests;

public class WorkflowAssigneeResolverUnitTests
{
    private static WorkflowDbContext CreateWorkflowDbContext()
    {
        var options = new DbContextOptionsBuilder<WorkflowDbContext>()
            .UseInMemoryDatabase(databaseName: $"wf-assignee-{Guid.NewGuid()}")
            .Options;
        return new WorkflowDbContext(options);
    }

    private static IdentityDbContext CreateIdentityDbContext()
    {
        var options = new DbContextOptionsBuilder<IdentityDbContext>()
            .UseInMemoryDatabase(databaseName: $"id-assignee-{Guid.NewGuid()}")
            .Options;
        return new IdentityDbContext(options);
    }

    [Fact]
    public async Task SubmitAsync_WithSingleSpecificUser_ShouldAssignToThatUserInStepInstance()
    {
        // Arrange
        await using var wfDb = CreateWorkflowDbContext();
        var specificUserId = Guid.NewGuid();
        var submitterId = Guid.NewGuid();

        var def = new WorkflowDefinition
        {
            Id = Guid.NewGuid(),
            Code = "WF_CONTRACT_USER",
            EntityType = WorkflowEntityType.Contract,
            Name = "Quy trình chỉ định đích danh",
            Version = 1,
            IsActive = true,
            Steps =
            {
                new WorkflowStepDefinition
                {
                    Id = Guid.NewGuid(),
                    StepOrder = 1,
                    Name = "Giám đốc duyệt đích danh",
                    AssigneeType = AssigneeType.User,
                    AssigneeUserId = specificUserId,
                    OnReject = OnRejectAction.RevisionRequested
                }
            }
        };
        wfDb.WorkflowDefinitions.Add(def);
        await wfDb.SaveChangesAsync();

        var lookup = new StubUserDirectoryLookup(
            users: [new DirectoryUserSummary(specificUserId, "giamdoc_a", "Giám đốc A", Guid.NewGuid(), [], true)]);
        var service = new WorkflowSubmissionService(wfDb, lookup);

        // Act
        var result = await service.SubmitAsync(new WorkflowSubmissionRequest(
            "Contract",
            Guid.NewGuid(),
            submitterId));

        // Assert
        Assert.Equal(specificUserId, result.CurrentAssigneeUserId);

        var stepInstance = await wfDb.WorkflowStepInstances.SingleAsync(s => s.InstanceId == result.WorkflowInstanceId);
        Assert.Equal(specificUserId, stepInstance.AssigneeUserId);
        Assert.Equal(WorkflowStepStatus.Pending, stepInstance.Status);
    }

    [Fact]
    public async Task ResolveAssignee_WithSingleActiveRoleInDepartmentUser_ShouldAssignToThatUser()
    {
        // Arrange
        await using var wfDb = CreateWorkflowDbContext();
        var roleId = Guid.NewGuid();
        var deptId = Guid.NewGuid();
        var onlyUserId = Guid.NewGuid();

        var stepDef = new WorkflowStepDefinition
        {
            Id = Guid.NewGuid(),
            StepOrder = 1,
            Name = "Trưởng phòng Kinh doanh",
            AssigneeType = AssigneeType.RoleInDepartment,
            AssigneeRoleId = roleId,
            AssigneeDepartmentId = deptId
        };

        var lookup = new StubUserDirectoryLookup(
            users: [new DirectoryUserSummary(onlyUserId, "tp_kinhdoanh", "Trưởng phòng KD", deptId, [roleId], true)],
            roleName: "Trưởng phòng (MANAGER)",
            departmentName: "Phòng Kinh doanh (SALES)");

        var resolver = new WorkflowAssigneeResolver(wfDb, lookup);

        // Act
        var chosenUserId = await resolver.ResolveAssigneeUserIdAsync(stepDef);

        // Assert
        Assert.Equal(onlyUserId, chosenUserId);
    }

    [Fact]
    public async Task SubmitAsync_WithDifferentPendingCounts_ShouldPickLeastLoadedUserAndIgnoreNonPendingSteps()
    {
        // Arrange
        await using var wfDb = CreateWorkflowDbContext();
        var roleId = Guid.NewGuid();
        var deptId = Guid.NewGuid();

        var userA = Guid.NewGuid(); // 2 Pending
        var userB = Guid.NewGuid(); // 1 Pending
        var userC = Guid.NewGuid(); // 0 Pending (nhưng có 2 Waiting + 1 Approved -> không tính là Pending)

        // Seed existing workflow_step_instances
        wfDb.WorkflowStepInstances.AddRange(
            CreateStepInstance(userA, WorkflowStepStatus.Pending),
            CreateStepInstance(userA, WorkflowStepStatus.Pending),
            CreateStepInstance(userB, WorkflowStepStatus.Pending),
            CreateStepInstance(userC, WorkflowStepStatus.Waiting),
            CreateStepInstance(userC, WorkflowStepStatus.Waiting),
            CreateStepInstance(userC, WorkflowStepStatus.Approved));

        wfDb.WorkflowDefinitions.Add(new WorkflowDefinition
        {
            Id = Guid.NewGuid(),
            Code = "WF_CONTRACT_LEAST",
            EntityType = WorkflowEntityType.Contract,
            Name = "Quy trình Least Loaded",
            Version = 1,
            IsActive = true,
            Steps =
            {
                new WorkflowStepDefinition
                {
                    Id = Guid.NewGuid(),
                    StepOrder = 1,
                    Name = "Trưởng phòng duyệt",
                    AssigneeType = AssigneeType.RoleInDepartment,
                    AssigneeRoleId = roleId,
                    AssigneeDepartmentId = deptId
                }
            }
        });
        await wfDb.SaveChangesAsync();

        var lookup = new StubUserDirectoryLookup(
            users:
            [
                new DirectoryUserSummary(userA, "a_manager", "Manager A", deptId, [roleId], true),
                new DirectoryUserSummary(userB, "b_manager", "Manager B", deptId, [roleId], true),
                new DirectoryUserSummary(userC, "z_manager", "Manager Z", deptId, [roleId], true)
            ]);

        var service = new WorkflowSubmissionService(wfDb, lookup);

        // Act
        var result = await service.SubmitAsync(new WorkflowSubmissionRequest(
            "Contract",
            Guid.NewGuid(),
            Guid.NewGuid()));

        // Assert: Chọn userC (0 Pending) dù username bắt đầu bằng 'z_'
        Assert.Equal(userC, result.CurrentAssigneeUserId);

        var createdSteps = await wfDb.WorkflowStepInstances
            .Where(s => s.InstanceId == result.WorkflowInstanceId)
            .ToListAsync();
        Assert.Single(createdSteps);
        Assert.Equal(userC, createdSteps[0].AssigneeUserId);
        Assert.Equal(WorkflowStepStatus.Pending, createdSteps[0].Status);
    }

    [Fact]
    public async Task ResolveAssignee_WithEqualPendingCounts_ShouldTieBreakByUsernameAscending()
    {
        // Arrange
        await using var wfDb = CreateWorkflowDbContext();
        var roleId = Guid.NewGuid();
        var deptId = Guid.NewGuid();

        var userTran = Guid.NewGuid();
        var userAn = Guid.NewGuid();
        var userBinh = Guid.NewGuid();

        // Cả 3 người đều có đúng 1 bước Pending
        wfDb.WorkflowStepInstances.AddRange(
            CreateStepInstance(userTran, WorkflowStepStatus.Pending),
            CreateStepInstance(userAn, WorkflowStepStatus.Pending),
            CreateStepInstance(userBinh, WorkflowStepStatus.Pending));
        await wfDb.SaveChangesAsync();

        var stepDef = new WorkflowStepDefinition
        {
            Id = Guid.NewGuid(),
            StepOrder = 1,
            Name = "Duyệt bước 1",
            AssigneeType = AssigneeType.RoleInDepartment,
            AssigneeRoleId = roleId,
            AssigneeDepartmentId = deptId
        };

        var lookup = new StubUserDirectoryLookup(
            users:
            [
                new DirectoryUserSummary(userTran, "tran_manager", "Trần", deptId, [roleId], true),
                new DirectoryUserSummary(userBinh, "binh_manager", "Bình", deptId, [roleId], true),
                new DirectoryUserSummary(userAn, "An_manager", "An", deptId, [roleId], true)
            ]);

        var resolver = new WorkflowAssigneeResolver(wfDb, lookup);

        // Act
        var chosen = await resolver.ResolveAssigneeUserIdAsync(stepDef);

        // Assert: Chọn 'An_manager' theo thứ tự A -> Z (OrdinalIgnoreCase)
        Assert.Equal(userAn, chosen);
    }

    [Fact]
    public async Task SubmitAsync_WhenNoEligibleUser_ShouldThrow422WithRoleAndDepartmentDetails()
    {
        // Arrange
        await using var idDb = CreateIdentityDbContext();
        await using var wfDb = CreateWorkflowDbContext();

        var roleId = Guid.NewGuid();
        var deptId = Guid.NewGuid();

        idDb.Roles.Add(new Role { Id = roleId, Code = "MANAGER", Name = "Trưởng phòng" });
        idDb.Departments.Add(new Department { Id = deptId, Code = "FIN", Name = "Phòng Tài chính", IsActive = true });
        await idDb.SaveChangesAsync();

        wfDb.WorkflowDefinitions.Add(new WorkflowDefinition
        {
            Id = Guid.NewGuid(),
            Code = "WF_MISSING_APPROVER",
            EntityType = WorkflowEntityType.Contract,
            Name = "Quy trình thiếu người",
            Version = 1,
            IsActive = true,
            Steps =
            {
                new WorkflowStepDefinition
                {
                    Id = Guid.NewGuid(),
                    StepOrder = 1,
                    Name = "Tài chính duyệt",
                    AssigneeType = AssigneeType.RoleInDepartment,
                    AssigneeRoleId = roleId,
                    AssigneeDepartmentId = deptId
                }
            }
        });
        await wfDb.SaveChangesAsync();

        var realLookup = new UserDirectoryLookup(idDb);
        var service = new WorkflowSubmissionService(wfDb, realLookup);

        // Act & Assert
        var ex = await Assert.ThrowsAsync<UnprocessableEntityException>(() =>
            service.SubmitAsync(new WorkflowSubmissionRequest("Contract", Guid.NewGuid(), Guid.NewGuid())));

        Assert.Equal(422, (int)ex.StatusCode);
        Assert.Contains("Trưởng phòng (MANAGER)", ex.Message);
        Assert.Contains("Phòng Tài chính (FIN)", ex.Message);
    }

    [Fact]
    public async Task ResolveAssignee_ShouldIgnoreLockedUsersForBothRoleInDepartmentAndSpecificUser()
    {
        // Arrange
        await using var idDb = CreateIdentityDbContext();
        await using var wfDb = CreateWorkflowDbContext();

        var roleId = Guid.NewGuid();
        var deptId = Guid.NewGuid();

        idDb.Roles.Add(new Role { Id = roleId, Code = "MANAGER", Name = "Trưởng phòng" });
        idDb.Departments.Add(new Department { Id = deptId, Code = "SALES", Name = "Phòng Kinh doanh", IsActive = true });

        var lockedUser = new User
        {
            Id = Guid.NewGuid(),
            Username = "a_locked_manager",
            FullName = "Quản lý bị khóa",
            Email = "locked@qtkd.local",
            PasswordHash = "hash",
            DepartmentId = deptId,
            IsActive = false
        };
        var activeUser = new User
        {
            Id = Guid.NewGuid(),
            Username = "z_active_manager",
            FullName = "Quản lý đang hoạt động",
            Email = "active@qtkd.local",
            PasswordHash = "hash",
            DepartmentId = deptId,
            IsActive = true
        };

        idDb.Users.AddRange(lockedUser, activeUser);
        idDb.UserRoles.AddRange(
            new UserRole { UserId = lockedUser.Id, RoleId = roleId },
            new UserRole { UserId = activeUser.Id, RoleId = roleId });
        await idDb.SaveChangesAsync();

        // Active user đang có 3 bước Pending, nhưng vẫn phải được chọn vì lockedUser đã bị khóa
        wfDb.WorkflowStepInstances.AddRange(
            CreateStepInstance(activeUser.Id, WorkflowStepStatus.Pending),
            CreateStepInstance(activeUser.Id, WorkflowStepStatus.Pending),
            CreateStepInstance(activeUser.Id, WorkflowStepStatus.Pending));
        await wfDb.SaveChangesAsync();

        var realLookup = new UserDirectoryLookup(idDb);
        var resolver = new WorkflowAssigneeResolver(wfDb, realLookup);

        // Act 1: RoleInDepartment bỏ qua người bị khóa
        var roleStep = new WorkflowStepDefinition
        {
            Id = Guid.NewGuid(),
            StepOrder = 1,
            Name = "Duyệt theo vai trò",
            AssigneeType = AssigneeType.RoleInDepartment,
            AssigneeRoleId = roleId,
            AssigneeDepartmentId = deptId
        };
        var chosenFromRole = await resolver.ResolveAssigneeUserIdAsync(roleStep);
        Assert.Equal(activeUser.Id, chosenFromRole);

        // Act 2: Specific User bị khóa phải báo lỗi 422
        var lockedSpecificStep = new WorkflowStepDefinition
        {
            Id = Guid.NewGuid(),
            StepOrder = 2,
            Name = "Duyệt đích danh bị khóa",
            AssigneeType = AssigneeType.User,
            AssigneeUserId = lockedUser.Id
        };
        var ex = await Assert.ThrowsAsync<UnprocessableEntityException>(() =>
            resolver.ResolveAssigneeUserIdAsync(lockedSpecificStep));
        Assert.Equal(422, (int)ex.StatusCode);
    }

    private static WorkflowStepInstance CreateStepInstance(Guid assigneeUserId, WorkflowStepStatus status)
    {
        return new WorkflowStepInstance
        {
            Id = Guid.NewGuid(),
            InstanceId = Guid.NewGuid(),
            StepDefinitionId = Guid.NewGuid(),
            StepOrder = 1,
            AssigneeUserId = assigneeUserId,
            Status = status
        };
    }

    private sealed class StubUserDirectoryLookup : IUserDirectoryLookup
    {
        private readonly IReadOnlyList<DirectoryUserSummary> _users;
        private readonly string? _roleName;
        private readonly string? _departmentName;

        public StubUserDirectoryLookup(
            IReadOnlyList<DirectoryUserSummary> users,
            string? roleName = null,
            string? departmentName = null)
        {
            _users = users;
            _roleName = roleName;
            _departmentName = departmentName;
        }

        public Task<IReadOnlyList<DirectoryUserSummary>> GetActiveUsersByRoleAndDepartmentAsync(
            Guid roleId,
            Guid departmentId,
            CancellationToken ct = default)
        {
            var matched = _users
                .Where(u => u.IsActive && u.DepartmentId == departmentId && u.RoleIds.Contains(roleId))
                .ToList();
            return Task.FromResult<IReadOnlyList<DirectoryUserSummary>>(matched);
        }

        public Task<IReadOnlyDictionary<Guid, DirectoryUserSummary>> GetUsersByIdsAsync(
            IEnumerable<Guid> userIds,
            CancellationToken ct = default)
        {
            var set = userIds.ToHashSet();
            var dict = _users.Where(u => set.Contains(u.Id)).ToDictionary(u => u.Id);
            return Task.FromResult<IReadOnlyDictionary<Guid, DirectoryUserSummary>>(dict);
        }

        public Task<Guid?> ResolveValidActorOrDefaultAsync(Guid? preferredUserId, CancellationToken ct = default)
            => Task.FromResult(preferredUserId);

        public Task<(string? RoleName, string? DepartmentName)> GetRoleAndDepartmentNamesAsync(
            Guid roleId,
            Guid departmentId,
            CancellationToken ct = default)
            => Task.FromResult((_roleName, _departmentName));
    }
}
