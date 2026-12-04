using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Qtkd.Modules.Identity.Persistence;
using Qtkd.Modules.Identity.Services;
using Qtkd.Modules.Workflow.Authorization;
using Qtkd.Modules.Workflow.Entities;
using Qtkd.Modules.Workflow.Persistence;
using Xunit;

namespace Qtkd.UnitTests;

/// <summary>
/// TASK-55: Unit test phân quyền theo ngữ cảnh người được giao và seed quyền vai trò.
/// </summary>
[Trait("Task", "55")]
public class WorkflowContextAuthorizationUnitTests
{
    private static WorkflowDbContext CreateWorkflowDbContext()
    {
        var options = new DbContextOptionsBuilder<WorkflowDbContext>()
            .UseInMemoryDatabase($"wf-auth-t55-{Guid.NewGuid()}")
            .Options;
        return new WorkflowDbContext(options);
    }

    private static IdentityDbContext CreateIdentityDbContext()
    {
        var options = new DbContextOptionsBuilder<IdentityDbContext>()
            .UseInMemoryDatabase($"id-auth-t55-{Guid.NewGuid()}")
            .Options;
        return new IdentityDbContext(options);
    }

    [Fact]
    public async Task WorkflowStepAssigneeHandler_ManagerA_CannotApproveStepAssignedToManagerB()
    {
        // Arrange
        await using var wfDb = CreateWorkflowDbContext();
        var managerAId = Guid.NewGuid();
        var managerBId = Guid.NewGuid();
        var instanceId = Guid.NewGuid();
        var stepId = Guid.NewGuid();

        wfDb.WorkflowInstances.Add(new WorkflowInstance
        {
            Id = instanceId,
            DefinitionId = Guid.NewGuid(),
            EntityType = WorkflowEntityType.Contract,
            EntityId = Guid.NewGuid(),
            Status = WorkflowInstanceStatus.Running,
            CurrentStepOrder = 1,
            StartedByUserId = Guid.NewGuid(),
            Steps =
            {
                new WorkflowStepInstance
                {
                    Id = stepId,
                    InstanceId = instanceId,
                    StepDefinitionId = Guid.NewGuid(),
                    StepOrder = 1,
                    AssigneeUserId = managerBId,
                    Status = WorkflowStepStatus.Pending
                }
            }
        });
        await wfDb.SaveChangesAsync();

        var handler = new WorkflowStepAssigneeHandler(wfDb);
        var requirement = new WorkflowStepAssigneeRequirement();

        // Manager A có đầy đủ role MANAGER + quyền duyệt nhưng KHÔNG phải assignee bước hiện tại
        var managerAPrincipal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, managerAId.ToString()),
            new Claim(ClaimTypes.Role, "MANAGER"),
            new Claim("permission", "contract.approve"),
            new Claim("permission", "workflow.approve")
        ], "TestAuth"));

        var contextA = new AuthorizationHandlerContext([requirement], managerAPrincipal, instanceId);

        // Act
        await handler.HandleAsync(contextA);

        // Assert
        Assert.False(contextA.HasSucceeded);
        Assert.True(contextA.HasFailed);
    }

    [Fact]
    public async Task WorkflowStepAssigneeHandler_AdminRole_CannotBypassAssigneeCheck()
    {
        // Arrange
        await using var wfDb = CreateWorkflowDbContext();
        var adminId = Guid.NewGuid();
        var managerBId = Guid.NewGuid();
        var instanceId = Guid.NewGuid();

        wfDb.WorkflowInstances.Add(new WorkflowInstance
        {
            Id = instanceId,
            DefinitionId = Guid.NewGuid(),
            EntityType = WorkflowEntityType.Contract,
            EntityId = Guid.NewGuid(),
            Status = WorkflowInstanceStatus.Running,
            CurrentStepOrder = 1,
            StartedByUserId = Guid.NewGuid(),
            Steps =
            {
                new WorkflowStepInstance
                {
                    Id = Guid.NewGuid(),
                    InstanceId = instanceId,
                    StepDefinitionId = Guid.NewGuid(),
                    StepOrder = 1,
                    AssigneeUserId = managerBId,
                    Status = WorkflowStepStatus.Pending
                }
            }
        });
        await wfDb.SaveChangesAsync();

        var handler = new WorkflowStepAssigneeHandler(wfDb);
        var requirement = new WorkflowStepAssigneeRequirement();
        var adminPrincipal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, adminId.ToString()),
            new Claim(ClaimTypes.Role, "ADMIN"),
            new Claim("permission", "workflow.approve"),
            new Claim("permission", "contract.approve")
        ], "TestAuth"));

        var context = new AuthorizationHandlerContext([requirement], adminPrincipal, instanceId);

        // Act
        await handler.HandleAsync(context);

        // Assert
        Assert.False(context.HasSucceeded);
        Assert.True(context.HasFailed);
    }

    [Fact]
    public async Task WorkflowStepAssigneeHandler_AssignedManagerB_ShouldSucceed()
    {
        // Arrange
        await using var wfDb = CreateWorkflowDbContext();
        var managerBId = Guid.NewGuid();
        var instanceId = Guid.NewGuid();

        wfDb.WorkflowInstances.Add(new WorkflowInstance
        {
            Id = instanceId,
            DefinitionId = Guid.NewGuid(),
            EntityType = WorkflowEntityType.Contract,
            EntityId = Guid.NewGuid(),
            Status = WorkflowInstanceStatus.Running,
            CurrentStepOrder = 1,
            StartedByUserId = Guid.NewGuid(),
            Steps =
            {
                new WorkflowStepInstance
                {
                    Id = Guid.NewGuid(),
                    InstanceId = instanceId,
                    StepDefinitionId = Guid.NewGuid(),
                    StepOrder = 1,
                    AssigneeUserId = managerBId,
                    Status = WorkflowStepStatus.Pending
                }
            }
        });
        await wfDb.SaveChangesAsync();

        var handler = new WorkflowStepAssigneeHandler(wfDb);
        var requirement = new WorkflowStepAssigneeRequirement();
        var managerBPrincipal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, managerBId.ToString()),
            new Claim(ClaimTypes.Role, "MANAGER")
        ], "TestAuth"));

        var context = new AuthorizationHandlerContext([requirement], managerBPrincipal, instanceId);

        // Act
        await handler.HandleAsync(context);

        // Assert
        Assert.True(context.HasSucceeded);
        Assert.False(context.HasFailed);
    }

    [Fact]
    public async Task IdentityDbSeeder_ShouldSeedRequiredSprint2PermissionsAndRoleMappings()
    {
        // Arrange
        await using var idDb = CreateIdentityDbContext();
        var seeder = new IdentityDbSeeder(idDb, new PasswordHasher(), NullLogger<IdentityDbSeeder>.Instance);

        // Act
        await seeder.SeedAsync();

        // Assert
        var permCodes = await idDb.Permissions.Select(p => p.Code).ToListAsync();
        Assert.Contains("contract.submit", permCodes);
        Assert.Contains("contract.approve", permCodes);
        Assert.Contains("workflow.configure", permCodes);
        Assert.Contains("user.manage", permCodes);

        var rolePerms = await idDb.RolePermissions
            .Include(rp => rp.Role)
            .Include(rp => rp.Permission)
            .ToListAsync();

        bool HasPerm(string roleCode, string permCode) =>
            rolePerms.Any(rp => rp.Role?.Code == roleCode && rp.Permission?.Code == permCode);

        Assert.True(HasPerm("ADMIN", "user.manage"));
        Assert.True(HasPerm("ADMIN", "workflow.configure"));
        Assert.True(HasPerm("ADMIN", "contract.submit"));
        Assert.True(HasPerm("ADMIN", "contract.approve"));

        Assert.True(HasPerm("DIRECTOR", "contract.approve"));
        Assert.True(HasPerm("MANAGER", "contract.approve"));
        Assert.True(HasPerm("MANAGER", "contract.submit"));
        Assert.False(HasPerm("MANAGER", "user.manage"));
        Assert.False(HasPerm("MANAGER", "workflow.configure"));
        Assert.True(HasPerm("STAFF", "contract.submit"));
        Assert.False(HasPerm("STAFF", "contract.approve"));
    }
}
