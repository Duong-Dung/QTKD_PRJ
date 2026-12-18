using Microsoft.EntityFrameworkCore;
using Npgsql;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Identity.Entities;
using Qtkd.Modules.Identity.Persistence;
using Qtkd.Modules.Workflow.DTOs;
using Qtkd.Modules.Workflow.Entities;
using Qtkd.Modules.Workflow.Persistence;
using Qtkd.Modules.Workflow.Services;

namespace Qtkd.UnitTests;

public class WorkflowConfigurationServiceTests
{
    private static WorkflowDbContext CreateWorkflowDbContext() => new(new DbContextOptionsBuilder<WorkflowDbContext>()
        .UseInMemoryDatabase($"workflow-config-{Guid.NewGuid()}").Options);

    private static IdentityDbContext CreateIdentityDbContext() => new(new DbContextOptionsBuilder<IdentityDbContext>()
        .UseInMemoryDatabase($"identity-config-{Guid.NewGuid()}").Options);

    private static WorkflowDefinitionRequest Request(params WorkflowStepRequest[] steps) => new()
    {
        Code = "TEST", Name = "Test workflow", EntityType = WorkflowEntityType.Contract,
        Steps = steps.ToList()
    };

    private static WorkflowStepRequest UserStep(Guid userId, int order, string name) => new()
    {
        StepOrder = order, Name = name, AssigneeType = AssigneeType.User, AssigneeUserId = userId
    };

    private sealed class FailingWorkflowDbContext(DbContextOptions<WorkflowDbContext> options, Exception failure)
        : WorkflowDbContext(options)
    {
        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) => throw failure;
    }

    [Theory]
    [InlineData("unique")]
    [InlineData("concurrency")]
    [InlineData("foreignKey")]
    public async Task DatabaseConflicts_AreTranslatedTo409(string failure)
    {
        Exception exception = failure switch
        {
            "concurrency" => new DbUpdateConcurrencyException("Concurrent update"),
            "unique" => new DbUpdateException("Unique conflict", new PostgresException("Duplicate", "ERROR", "ERROR", PostgresErrorCodes.UniqueViolation)),
            _ => new DbUpdateException("Foreign key conflict", new PostgresException("Missing reference", "ERROR", "ERROR", PostgresErrorCodes.ForeignKeyViolation))
        };
        await using var db = new FailingWorkflowDbContext(new DbContextOptionsBuilder<WorkflowDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options, exception);
        await using var identity = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var user = new User { Username = "approver" };
        identity.Users.Add(user);
        await identity.SaveChangesAsync();
        var service = new WorkflowConfigurationService(db, identity);
        var request = new WorkflowDefinitionRequest
        {
            Code = "TEST", Name = "Test", EntityType = WorkflowEntityType.Contract,
            Steps = [new WorkflowStepRequest { StepOrder = 1, Name = "Review", AssigneeType = AssigneeType.User, AssigneeUserId = user.Id }]
        };
        var result = await Assert.ThrowsAsync<ConflictException>(() => service.SaveAsync(null, request, user.Id, default));
        Assert.Equal(System.Net.HttpStatusCode.Conflict, result.StatusCode);
    }

    [Theory]
    [InlineData("no-steps")]
    [InlineData("blank-step")]
    public async Task SaveAsync_WithEmptyStep_IsRejectedWithoutWriting(string emptyStep)
    {
        await using var db = CreateWorkflowDbContext();
        await using var identity = CreateIdentityDbContext();
        var approver = new User { Username = "approver" };
        identity.Users.Add(approver);
        await identity.SaveChangesAsync();

        var request = new WorkflowDefinitionRequest
        {
            Code = "TEST", Name = "Test workflow", EntityType = WorkflowEntityType.Contract,
            Steps = emptyStep == "no-steps" ? [] : [UserStep(approver.Id, 1, " ")]
        };
        var service = new WorkflowConfigurationService(db, identity);

        await Assert.ThrowsAsync<ValidationAppException>(() => service.SaveAsync(null, request, approver.Id, default));

        Assert.Empty(await db.WorkflowDefinitions.ToListAsync());
    }

    [Fact]
    public async Task SaveAsync_WithValidReorderedSteps_PersistsContiguousOrder()
    {
        await using var db = CreateWorkflowDbContext();
        await using var identity = CreateIdentityDbContext();
        var approver = new User { Username = "approver" };
        identity.Users.Add(approver);
        await identity.SaveChangesAsync();
        var service = new WorkflowConfigurationService(db, identity);
        var request = Request(
            UserStep(approver.Id, 2, "Legal"),
            UserStep(approver.Id, 1, "Sales"));

        var saved = await service.SaveAsync(null, request, approver.Id, default);

        Assert.Equal(new[] { 1, 2 }, saved.Steps.Select(step => step.StepOrder));
        Assert.Equal(new[] { "Sales", "Legal" }, saved.Steps.Select(step => step.Name));
    }

    [Fact]
    public async Task SaveAsync_WhenUpdatingDefinition_KeepsRunningInstanceAndOldStepsOnOldVersion()
    {
        await using var db = CreateWorkflowDbContext();
        await using var identity = CreateIdentityDbContext();
        var approver = new User { Username = "approver" };
        identity.Users.Add(approver);
        await identity.SaveChangesAsync();
        var service = new WorkflowConfigurationService(db, identity);
        var created = await service.SaveAsync(null, Request(
            UserStep(approver.Id, 1, "Sales"),
            UserStep(approver.Id, 2, "Legal")), approver.Id, default);
        var oldDefinition = await db.WorkflowDefinitions.Include(definition => definition.Steps)
            .SingleAsync(definition => definition.Id == created.Id);
        var oldStepIds = oldDefinition.Steps.OrderBy(step => step.StepOrder).Select(step => step.Id).ToArray();
        var instance = new WorkflowInstance
        {
            Id = Guid.NewGuid(), DefinitionId = oldDefinition.Id, EntityType = WorkflowEntityType.Contract,
            EntityId = Guid.NewGuid(), StartedByUserId = approver.Id, Status = WorkflowInstanceStatus.Running
        };
        var runningStep = new WorkflowStepInstance
        {
            Id = Guid.NewGuid(), InstanceId = instance.Id, StepDefinitionId = oldStepIds[0],
            StepOrder = 1, AssigneeUserId = approver.Id, Status = WorkflowStepStatus.Pending
        };
        db.WorkflowInstances.Add(instance);
        db.WorkflowStepInstances.Add(runningStep);
        await db.SaveChangesAsync();

        var update = new WorkflowDefinitionRequest
        {
            Id = created.Id, Code = created.Code, EntityType = created.EntityType,
            Name = created.Name, Version = created.Version, IsActive = true,
            Steps =
            [
                new WorkflowStepRequest { Id = oldStepIds[1], StepOrder = 1, Name = "Legal", AssigneeType = AssigneeType.User, AssigneeUserId = approver.Id },
                new WorkflowStepRequest { Id = oldStepIds[0], StepOrder = 2, Name = "Sales", AssigneeType = AssigneeType.User, AssigneeUserId = approver.Id }
            ]
        };

        var updated = await service.SaveAsync(created.Id, update, approver.Id, default);

        Assert.Equal(2, updated.Version);
        Assert.Equal(new[] { "Legal", "Sales" }, updated.Steps.Select(step => step.Name));
        Assert.False((await db.WorkflowDefinitions.SingleAsync(definition => definition.Id == oldDefinition.Id)).IsActive);
        Assert.Equal(2, await db.WorkflowDefinitions.CountAsync(definition => definition.Code == created.Code));
        Assert.Equal(oldDefinition.Id, (await db.WorkflowInstances.SingleAsync(x => x.Id == instance.Id)).DefinitionId);
        Assert.Equal(oldStepIds[0], (await db.WorkflowStepInstances.SingleAsync(x => x.Id == runningStep.Id)).StepDefinitionId);
        Assert.Equal(oldStepIds, await db.WorkflowStepDefinitions.Where(step => step.DefinitionId == oldDefinition.Id)
            .OrderBy(step => step.StepOrder).Select(step => step.Id).ToArrayAsync());
    }

    [Fact]
    public async Task CountAsync_ReturnsZeroOneAndManyActiveAssignees_ExcludingLockedUsers()
    {
        await using var db = CreateWorkflowDbContext();
        await using var identity = CreateIdentityDbContext();
        var department = new Department { Code = "SALES", Name = "Sales", IsActive = true };
        var role = new Role { Code = "MANAGER", Name = "Manager" };
        var emptyRole = new Role { Code = "EMPTY", Name = "No members" };
        var activeOne = new User { Username = "manager-a", Department = department, UserRoles = [new UserRole { Role = role }] };
        var locked = new User { Username = "manager-locked", Department = department, IsActive = false,
            UserRoles = [new UserRole { Role = role }] };
        identity.Roles.Add(emptyRole);
        identity.Users.AddRange(activeOne, locked);
        await identity.SaveChangesAsync();
        var service = new WorkflowConfigurationService(db, identity);

        Task<int> Count(Guid roleId, Guid departmentId) => service.CountAsync(new AssigneeCountQuery
        {
            AssigneeType = AssigneeType.RoleInDepartment, RoleId = roleId, DepartmentId = departmentId
        }, default);

        Assert.Equal(0, await Count(emptyRole.Id, department.Id));
        Assert.Equal(1, await Count(role.Id, department.Id));
        var activeTwo = new User { Username = "manager-b", Department = department,
            UserRoles = [new UserRole { Role = role }] };
        identity.Users.Add(activeTwo);
        await identity.SaveChangesAsync();
        Assert.Equal(2, await Count(role.Id, department.Id));
        activeTwo.IsActive = false;
        activeOne.IsActive = false;
        await identity.SaveChangesAsync();
        Assert.Equal(0, await Count(role.Id, department.Id));
        activeOne.IsActive = true;
        await identity.SaveChangesAsync();
        Assert.Equal(1, await service.CountAsync(new AssigneeCountQuery
        {
            AssigneeType = AssigneeType.User, UserId = activeOne.Id
        }, default));
        Assert.Equal(0, await service.CountAsync(new AssigneeCountQuery
        {
            AssigneeType = AssigneeType.User, UserId = locked.Id
        }, default));
    }
}
