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
}
