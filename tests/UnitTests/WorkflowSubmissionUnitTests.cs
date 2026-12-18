using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.BuildingBlocks.Workflow;
using Qtkd.Modules.Workflow.Entities;
using Qtkd.Modules.Workflow.Persistence;
using Qtkd.Modules.Workflow.Services;

namespace Qtkd.UnitTests;

public class WorkflowSubmissionUnitTests
{
    private static WorkflowDbContext Database() => new(new DbContextOptionsBuilder<WorkflowDbContext>()
        .UseInMemoryDatabase("task46-" + Guid.NewGuid()).Options);

    private sealed class Resolver : IWorkflowAssigneeResolver
    {
        public readonly Guid First = Guid.NewGuid();
        public readonly Guid Second = Guid.NewGuid();
        public readonly List<int> Calls = [];
        public bool FailSecond { get; set; }
        public Task<Dictionary<Guid, int>> LoadPendingCountsAsync(CancellationToken ct = default) => Task.FromResult(new Dictionary<Guid, int>());
        public Task<Guid> ResolveAssigneeUserIdAsync(WorkflowStepDefinition stepDef, Dictionary<Guid, int>? pendingCounts = null,
            IReadOnlyDictionary<Guid, DirectoryUserSummary>? directUsersById = null, CancellationToken ct = default)
        {
            Calls.Add(stepDef.StepOrder);
            if (FailSecond && stepDef.StepOrder == 2) throw new UnprocessableEntityException("Bước 2 thiếu người duyệt.");
            return Task.FromResult(stepDef.StepOrder == 1 ? First : Second);
        }
    }

    private static async Task<WorkflowDefinition> SeedAsync(WorkflowDbContext db)
    {
        var definition = new WorkflowDefinition { Code = "CONTRACT_TEST", EntityType = WorkflowEntityType.Contract, Name = "Test", IsActive = true,
            Steps = Enumerable.Range(1, 2).Select(order => new WorkflowStepDefinition { StepOrder = order, Name = "Step " + order,
                AssigneeType = AssigneeType.RoleInDepartment, AssigneeRoleId = Guid.NewGuid(), AssigneeDepartmentId = Guid.NewGuid() }).ToList() };
        db.WorkflowDefinitions.Add(definition);
        await db.SaveChangesAsync();
        return definition;
    }

    [Fact]
    public async Task Submit_UsesTask67Resolver_AndAtomicallyStoresInstanceStepsHistoryAndCachedResult()
    {
        await using var db = Database();
        var definition = await SeedAsync(db);
        var resolver = new Resolver();
        var service = new WorkflowSubmissionService(db, assigneeResolver: resolver);
        var request = new WorkflowSubmissionRequest("Contract", Guid.NewGuid(), Guid.NewGuid(), "  task46-key  ", "  Đề nghị duyệt  ");
        var result = await service.SubmitAsync(request);
        Assert.Equal(new[] { 1, 2 }, resolver.Calls);
        Assert.False(result.IsIdempotentReplay);
        Assert.Equal(resolver.First, result.CurrentAssigneeUserId);
        var instance = await db.WorkflowInstances.Include(x => x.Steps).Include(x => x.History).SingleAsync();
        Assert.Equal(definition.Id, instance.DefinitionId);
        Assert.Equal(WorkflowInstanceStatus.Running, instance.Status);
        Assert.Equal(new[] { WorkflowStepStatus.Pending, WorkflowStepStatus.Waiting }, instance.Steps.OrderBy(x => x.StepOrder).Select(x => x.Status));
        Assert.Equal(resolver.Second, instance.Steps.Single(x => x.StepOrder == 2).AssigneeUserId);
        Assert.Equal("Đề nghị duyệt", instance.History.Single().Comment);
        Assert.Equal(WorkflowAction.Submit, instance.History.Single().Action);
        var record = await db.IdempotencyRecords.SingleAsync();
        Assert.Equal("task46-key", record.IdempotencyKey);
        Assert.Equal(request.SubmittedByUserId, record.UserId);
        Assert.Equal(200, record.ResponseStatus);
        Assert.Equal(64, record.RequestHash.Length);
        Assert.InRange(record.ExpiresAt, DateTimeOffset.UtcNow.AddHours(23), DateTimeOffset.UtcNow.AddHours(25));
        Assert.Equal(result, JsonSerializer.Deserialize<WorkflowSubmissionResult>(record.ResponseBody!, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    [Fact]
    public async Task Replay_ReturnsFirstSnapshot_EvenAfterDefinitionOrInstanceChanges()
    {
        await using var db = Database();
        var definition = await SeedAsync(db);
        var resolver = new Resolver();
        var service = new WorkflowSubmissionService(db, assigneeResolver: resolver);
        var request = new WorkflowSubmissionRequest("Contract", Guid.NewGuid(), Guid.NewGuid(), "same-key", "First comment");
        var first = await service.SubmitAsync(request);
        (await db.WorkflowInstances.SingleAsync()).Status = WorkflowInstanceStatus.Approved;
        definition.IsActive = false;
        await db.SaveChangesAsync();
        var replay = await service.SubmitAsync(request with { EntityType = "contracts", Comment = "Changed comment" });
        Assert.Equal(first with { IsIdempotentReplay = true }, replay);
        Assert.Equal(2, resolver.Calls.Count);
        Assert.Equal(1, await db.WorkflowInstances.CountAsync());
        Assert.Equal(1, await db.WorkflowHistory.CountAsync());
        Assert.Equal(1, await db.IdempotencyRecords.CountAsync());
    }

    [Fact]
    public async Task KeyIsScopedToUser_AndCannotBeReusedForDifferentDocumentWithinTtl()
    {
        await using var db = Database();
        await SeedAsync(db);
        var service = new WorkflowSubmissionService(db, assigneeResolver: new Resolver());
        var request = new WorkflowSubmissionRequest("Contract", Guid.NewGuid(), Guid.NewGuid(), "shared-key");
        await service.SubmitAsync(request);
        await Assert.ThrowsAsync<ConflictException>(() => service.SubmitAsync(request with { EntityId = Guid.NewGuid() }));
        await Assert.ThrowsAsync<ConflictException>(() => service.FindByIdempotencyKeyAsync(request.SubmittedByUserId, "shared-key", "Contract", Guid.NewGuid()));
        await service.SubmitAsync(request with { EntityId = Guid.NewGuid(), SubmittedByUserId = Guid.NewGuid() });
        Assert.Equal(2, await db.IdempotencyRecords.CountAsync());
    }

    [Fact]
    public async Task DifferentKeyForRunningDocument_Returns409_WithoutCachingFailure()
    {
        await using var db = Database(); await SeedAsync(db);
        var service = new WorkflowSubmissionService(db, assigneeResolver: new Resolver());
        var request = new WorkflowSubmissionRequest("Contract", Guid.NewGuid(), Guid.NewGuid(), "key-a");
        await service.SubmitAsync(request);
        await Assert.ThrowsAsync<ConflictException>(() => service.SubmitAsync(request with { IdempotencyKey = "key-b" }));
        Assert.Equal(1, await db.WorkflowInstances.CountAsync());
        Assert.Equal(1, await db.IdempotencyRecords.CountAsync());
    }

    [Fact]
    public async Task ExpiredKey_ReusesRecordOnlyAfterPreviousInstanceIsTerminal()
    {
        await using var db = Database(); await SeedAsync(db);
        var service = new WorkflowSubmissionService(db, assigneeResolver: new Resolver());
        var request = new WorkflowSubmissionRequest("Contract", Guid.NewGuid(), Guid.NewGuid(), "expired-key");
        var first = await service.SubmitAsync(request);
        (await db.IdempotencyRecords.SingleAsync()).ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(-1);
        await db.SaveChangesAsync();
        Assert.Null(await service.FindByIdempotencyKeyAsync(request.SubmittedByUserId, "expired-key"));
        await Assert.ThrowsAsync<ConflictException>(() => service.SubmitAsync(request));
        (await db.WorkflowInstances.SingleAsync()).Status = WorkflowInstanceStatus.RevisionRequested;
        await db.SaveChangesAsync();
        var resubmitted = await service.SubmitAsync(request);
        Assert.NotEqual(first.WorkflowInstanceId, resubmitted.WorkflowInstanceId);
        Assert.False(resubmitted.IsIdempotentReplay);
        Assert.Equal(1, await db.IdempotencyRecords.CountAsync());
    }

    [Fact]
    public async Task MissingAssigneeInLaterStep_DoesNotPersistPartialWorkflowOrKey()
    {
        await using var db = Database(); await SeedAsync(db);
        var service = new WorkflowSubmissionService(db, assigneeResolver: new Resolver { FailSecond = true });
        await Assert.ThrowsAsync<UnprocessableEntityException>(() => service.SubmitAsync(new("Contract", Guid.NewGuid(), Guid.NewGuid(), "missing")));
        Assert.Empty(await db.WorkflowInstances.ToListAsync()); Assert.Empty(await db.WorkflowStepInstances.ToListAsync());
        Assert.Empty(await db.WorkflowHistory.ToListAsync()); Assert.Empty(await db.IdempotencyRecords.ToListAsync());
    }

    [Theory]
    [InlineData("missingDefinition")]
    [InlineData("inactive")]
    [InlineData("emptySteps")]
    [InlineData("invalidOrder")]
    public async Task InvalidDefinition_Returns422(string scenario)
    {
        await using var db = Database();
        if (scenario != "missingDefinition")
        {
            var definition = await SeedAsync(db);
            if (scenario == "inactive") definition.IsActive = false;
            if (scenario == "emptySteps") db.WorkflowStepDefinitions.RemoveRange(definition.Steps);
            if (scenario == "invalidOrder") definition.Steps.First().StepOrder = 3;
            await db.SaveChangesAsync();
        }
        var service = new WorkflowSubmissionService(db, assigneeResolver: new Resolver());
        await Assert.ThrowsAsync<UnprocessableEntityException>(() => service.SubmitAsync(new("Contract", Guid.NewGuid(), Guid.NewGuid(), "invalid-definition")));
        Assert.Empty(await db.IdempotencyRecords.ToListAsync());
    }

    [Theory]
    [InlineData("actor")]
    [InlineData("entityId")]
    [InlineData("entityType")]
    [InlineData("key")]
    [InlineData("comment")]
    public async Task InvalidRequest_Returns400BeforeAnyWrites(string field)
    {
        await using var db = Database(); await SeedAsync(db);
        var request = new WorkflowSubmissionRequest("Contract", Guid.NewGuid(), Guid.NewGuid(), "valid");
        request = field switch
        {
            "actor" => request with { SubmittedByUserId = Guid.Empty },
            "entityId" => request with { EntityId = Guid.Empty },
            "entityType" => request with { EntityType = "Unknown" },
            "key" => request with { IdempotencyKey = new string('K', 101) },
            _ => request with { Comment = new string('C', 1001) }
        };
        await Assert.ThrowsAsync<ValidationAppException>(() => new WorkflowSubmissionService(db).SubmitAsync(request));
        Assert.Empty(await db.WorkflowInstances.ToListAsync()); Assert.Empty(await db.IdempotencyRecords.ToListAsync());
    }

    [Fact]
    public async Task LegacyCallWithoutKey_StillPreventsSecondRunningWorkflow()
    {
        await using var db = Database(); await SeedAsync(db);
        var service = new WorkflowSubmissionService(db, assigneeResolver: new Resolver());
        var request = new WorkflowSubmissionRequest("Contract", Guid.NewGuid(), Guid.NewGuid());
        await service.SubmitAsync(request);
        await Assert.ThrowsAsync<ConflictException>(() => service.SubmitAsync(request));
        Assert.Empty(await db.IdempotencyRecords.ToListAsync());
    }
}
