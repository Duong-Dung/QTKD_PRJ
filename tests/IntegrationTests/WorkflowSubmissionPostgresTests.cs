using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Qtkd.Api.Persistence;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.BuildingBlocks.Workflow;
using Qtkd.Modules.Contracts.DTOs;
using Qtkd.Modules.Workflow.Entities;
using Qtkd.Modules.Workflow.Persistence;
using Qtkd.Modules.Workflow.Services;

namespace Qtkd.IntegrationTests;

[Trait("Database", "PostgreSQL")]
[Trait("Task", "46")]
public class WorkflowSubmissionPostgresTests(PostgresWorkflowFixture fixture) : IClassFixture<PostgresWorkflowFixture>
{
    private IServiceProvider Services => fixture.Factory.Services;
    private static WorkflowSubmissionRequest Request(string? key = null) => new("Contract", Guid.NewGuid(), QtkdDataSeeder.Ids.UserNvKinhDoanh,
        key ?? "pg46-" + Guid.NewGuid(), "Đề nghị duyệt");

    private async Task<WorkflowSubmissionResult> SubmitAsync(WorkflowSubmissionRequest request)
    {
        using var scope = Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IWorkflowSubmissionClient>().SubmitAsync(request);
    }

    private async Task AssertSingleSubmissionAsync(WorkflowSubmissionRequest request, Guid instanceId)
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<WorkflowDbContext>();
        var instance = await db.WorkflowInstances.Include(x => x.Steps).Include(x => x.History).SingleAsync(x => x.EntityId == request.EntityId);
        Assert.Equal(instanceId, instance.Id);
        Assert.Equal(1, instance.CurrentStepOrder);
        Assert.Equal(WorkflowInstanceStatus.Running, instance.Status);
        Assert.Equal(3, instance.Steps.Count);
        Assert.Equal(WorkflowStepStatus.Pending, instance.Steps.Single(x => x.StepOrder == 1).Status);
        Assert.All(instance.Steps.Where(x => x.StepOrder > 1), x => Assert.Equal(WorkflowStepStatus.Waiting, x.Status));
        Assert.All(instance.Steps, x => Assert.NotEqual(Guid.Empty, x.AssigneeUserId));
        Assert.Single(instance.History);
        var record = await db.IdempotencyRecords.SingleAsync(x => x.UserId == request.SubmittedByUserId && x.IdempotencyKey == request.IdempotencyKey);
        Assert.Equal(200, record.ResponseStatus);
        Assert.Contains(instance.Id.ToString(), record.ResponseBody!);
    }

    [PostgresWorkflowFact]
    public async Task TenConcurrentSameKeyRequests_ReturnSameResult_AndPersistOnlyOneWorkflow()
    {
        using var client = fixture.Factory.CreateClient(); // Start host/migrations/seed once before racing.
        var request = Request();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = Enumerable.Range(0, 10).Select(async _ => { await ready.Task; return await SubmitAsync(request); }).ToArray();
        ready.SetResult();
        var results = await Task.WhenAll(tasks);
        Assert.Single(results.Select(x => x.WorkflowInstanceId).Distinct());
        Assert.Single(results, x => !x.IsIdempotentReplay);
        Assert.All(results, x => Assert.Equal(results[0] with { IsIdempotentReplay = x.IsIdempotentReplay }, x));
        await AssertSingleSubmissionAsync(request, results[0].WorkflowInstanceId);
    }

    [PostgresWorkflowFact]
    public async Task ConcurrentDifferentKeysForSameDocument_OnlyOneSucceeds()
    {
        using var client = fixture.Factory.CreateClient();
        var request = Request();
        async Task<bool> Attempt(int index)
        {
            try { await SubmitAsync(request with { IdempotencyKey = request.IdempotencyKey + "-" + index }); return true; }
            catch (ConflictException) { return false; }
        }
        var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(Attempt));
        Assert.Single(results, x => x);
        using var scope = Services.CreateScope();
        Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<WorkflowDbContext>().WorkflowInstances.CountAsync(x => x.EntityId == request.EntityId));
    }

    [PostgresWorkflowFact]
    public async Task SameKeyForDifferentDocuments_OneWins_OtherConflicts()
    {
        using var client = fixture.Factory.CreateClient();
        var request = Request();
        async Task<bool> Attempt(Guid id)
        {
            try { await SubmitAsync(request with { EntityId = id }); return true; }
            catch (ConflictException) { return false; }
        }
        var results = await Task.WhenAll(Attempt(request.EntityId), Attempt(Guid.NewGuid()));
        Assert.Single(results, x => x);
        using var scope = Services.CreateScope();
        Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<WorkflowDbContext>().IdempotencyRecords.CountAsync(x => x.IdempotencyKey == request.IdempotencyKey));
    }

    [PostgresWorkflowFact]
    public async Task FailedHistoryForeignKey_RollsBackInstanceStepsAndKey_AndRetrySucceeds()
    {
        using var client = fixture.Factory.CreateClient();
        var request = Request();
        fixture.Factory.Writes.FailNextSubmissionWithRealForeignKeyViolation();
        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => SubmitAsync(request));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, Assert.IsType<PostgresException>(exception.InnerException).SqlState);
        using (var scope = Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WorkflowDbContext>();
            Assert.False(await db.WorkflowInstances.AnyAsync(x => x.EntityId == request.EntityId));
            Assert.False(await db.IdempotencyRecords.AnyAsync(x => x.IdempotencyKey == request.IdempotencyKey));
        }
        var retry = await SubmitAsync(request);
        Assert.False(retry.IsIdempotentReplay);
        await AssertSingleSubmissionAsync(request, retry.WorkflowInstanceId);
    }

    [PostgresWorkflowFact]
    public async Task DatabaseIndexes_BlockDuplicateRunningAndUserKeyEvenWhenServiceIsBypassed()
    {
        using var client = fixture.Factory.CreateClient();
        var request = Request();
        var result = await SubmitAsync(request);
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<WorkflowDbContext>();
        var existing = await db.WorkflowInstances.AsNoTracking().SingleAsync(x => x.Id == result.WorkflowInstanceId);
        db.WorkflowInstances.Add(new WorkflowInstance { DefinitionId = existing.DefinitionId, EntityType = existing.EntityType,
            EntityId = existing.EntityId, StartedByUserId = existing.StartedByUserId });
        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        var postgres = Assert.IsType<PostgresException>(exception.InnerException);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, postgres.SqlState);
        Assert.Equal("uq_workflow_instances_entity_running", postgres.ConstraintName);
        db.ChangeTracker.Clear();
        var record = await db.IdempotencyRecords.AsNoTracking().SingleAsync(x => x.IdempotencyKey == request.IdempotencyKey);
        db.IdempotencyRecords.Add(new IdempotencyRecord { UserId = record.UserId, IdempotencyKey = record.IdempotencyKey,
            RequestHash = record.RequestHash, ResponseStatus = record.ResponseStatus, ResponseBody = record.ResponseBody, ExpiresAt = record.ExpiresAt });
        var duplicateKey = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        var keyError = Assert.IsType<PostgresException>(duplicateKey.InnerException);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, keyError.SqlState);
        Assert.Equal("uq_idempotency_records_user_id_idempotency_key", keyError.ConstraintName);
    }

    [PostgresWorkflowFact]
    public async Task MissingAssigneeInLaterStep_Returns422AndDoesNotPersistAnything()
    {
        using var client = fixture.Factory.CreateClient();
        Guid definitionId;
        using (var scope = Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
            // Replace TASK-75's seeded definition only inside this test database to exercise missing candidates.
            foreach (var active in await db.WorkflowDefinitions.Where(x => x.EntityType == WorkflowEntityType.PriceList && x.IsActive).ToListAsync())
                active.IsActive = false;
            await db.SaveChangesAsync();
            var definition = new WorkflowDefinition { Code = "T46_EMPTY", Name = "Empty candidates", EntityType = WorkflowEntityType.PriceList,
                Steps = [new WorkflowStepDefinition { StepOrder = 1, Name = "First", AssigneeType = AssigneeType.User, AssigneeUserId = QtkdDataSeeder.Ids.UserGiamDoc },
                    new WorkflowStepDefinition { StepOrder = 2, Name = "Missing", AssigneeType = AssigneeType.RoleInDepartment,
                        AssigneeRoleId = QtkdDataSeeder.Ids.RoleDirector, AssigneeDepartmentId = QtkdDataSeeder.Ids.DeptKhaiThac }] };
            db.WorkflowDefinitions.Add(definition); await db.SaveChangesAsync(); definitionId = definition.Id;
        }
        var request = Request() with { EntityType = "PriceList" };
        var exception = await Assert.ThrowsAsync<UnprocessableEntityException>(() => SubmitAsync(request));
        Assert.Contains("Missing", exception.Message);
        using var verify = Services.CreateScope();
        var context = verify.ServiceProvider.GetRequiredService<WorkflowDbContext>();
        Assert.False(await context.WorkflowInstances.AnyAsync(x => x.DefinitionId == definitionId));
        Assert.False(await context.IdempotencyRecords.AnyAsync(x => x.IdempotencyKey == request.IdempotencyKey));
    }

    [PostgresWorkflowFact]
    public async Task ExistingHttpEndpoint_ReplaysHeaderWithoutDuplicatingTask47BusinessLogic()
    {
        using var client = WorkflowSubmissionTestData.AuthenticatedClient(fixture.Factory.CreateClient(), Services);
        var id = await WorkflowSubmissionTestData.ContractAsync(Services);
        var key = "http-pg46-" + Guid.NewGuid();
        var response = await WorkflowSubmissionTestData.PostAsync(client, id, key);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var first = (await response.Content.ReadFromJsonAsync<ContractSubmitResultDto>())!;
        var replayResponse = await WorkflowSubmissionTestData.PostAsync(client, id, key);
        Assert.True(replayResponse.StatusCode == HttpStatusCode.OK, await replayResponse.Content.ReadAsStringAsync());
        var replay = (await replayResponse.Content.ReadFromJsonAsync<ContractSubmitResultDto>())!;
        Assert.True(replay.IsIdempotentReplay);
        Assert.Equal(first.WorkflowInstanceId, replay.WorkflowInstanceId);
        await AssertSingleSubmissionAsync(new("Contract", id, QtkdDataSeeder.Ids.UserNvKinhDoanh, key), first.WorkflowInstanceId);
    }
}
