using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Qtkd.Api.Persistence;
using Qtkd.BuildingBlocks.Persistence;
using Qtkd.Modules.Contracts.DTOs;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Workflow.DTOs;
using Qtkd.Modules.Workflow.Entities;

namespace Qtkd.IntegrationTests;

[Trait("Database", "PostgreSQL")]
[Trait("Task", "53")]
public class WorkflowDecisionPostgresTests(PostgresWorkflowFixture fixture) : IClassFixture<PostgresWorkflowFixture>
{
    private IServiceProvider Services => fixture.Factory.Services;

    [PostgresWorkflowFact]
    public async Task ApproveMiddle_RetiresOldPendingBeforeActivatingNext_WithFrozenDefinition()
    {
        using var client = fixture.Factory.CreateClient(); var data = await WorkflowDecisionTestData.SeedAsync(Services);
        WorkflowInboxTestData.Authenticate(client, Services, data.Actor);
        var response = await WorkflowDecisionTestData.PostAsync(client, data, "approve");
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var result = (await response.Content.ReadFromJsonAsync<WorkflowDecisionResultDto>())!;
        Assert.Equal(data.NextActor, result.CurrentAssigneeUserId); Assert.Equal(data.StepIds[1], result.CurrentStepInstanceId);
        using var scope = Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
        var instance = await db.WorkflowInstances.Include(x => x.Steps).SingleAsync(x => x.Id == data.InstanceId);
        Assert.Equal(data.DefinitionId, instance.DefinitionId); Assert.Equal(2, instance.CurrentStepOrder);
        Assert.Equal(1, instance.Steps.Count(x => x.Status == WorkflowStepStatus.Pending));
        Assert.Equal(WorkflowStepStatus.Approved, instance.Steps.Single(x => x.Id == data.StepIds[0]).Status);
        Assert.Equal(data.NextActor, instance.Steps.Single(x => x.Id == data.StepIds[1]).AssigneeUserId);
        Assert.Equal(ContractStatus.UnderReview, (await db.Contracts.FindAsync(data.EntityId))!.Status);
    }

    [PostgresWorkflowFact]
    public async Task ApproveLast_AtomicallyCompletesContract_AndDuplicateRequestReturns409()
    {
        using var client = fixture.Factory.CreateClient(); var data = await WorkflowDecisionTestData.SeedAsync(Services, count: 1);
        WorkflowInboxTestData.Authenticate(client, Services, data.Actor);
        var response = await WorkflowDecisionTestData.PostAsync(client, data, "approve");
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Conflict, (await WorkflowDecisionTestData.PostAsync(client, data, "approve")).StatusCode);
        using var scope = Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
        Assert.Equal(WorkflowInstanceStatus.Approved, (await db.WorkflowInstances.FindAsync(data.InstanceId))!.Status);
        Assert.Equal(ContractStatus.Approved, (await db.Contracts.FindAsync(data.EntityId))!.Status);
        Assert.Equal(1, await db.WorkflowHistory.CountAsync(x => x.InstanceId == data.InstanceId && x.Action == WorkflowAction.Approve));
    }

    [PostgresWorkflowFact]
    public async Task RejectAndRevision_AreDifferentTerminalOutcomes_AndMigrationAllowsCancelledSteps()
    {
        using var client = fixture.Factory.CreateClient();
        foreach (var action in new[] { "reject", "request-revision" })
        {
            var data = await WorkflowDecisionTestData.SeedAsync(Services);
            WorkflowInboxTestData.Authenticate(client, Services, data.Actor);
            var response = await WorkflowDecisionTestData.PostAsync(client, data, action, comment: "  Lý do đầy đủ  ");
            Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
            using var scope = Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
            var instance = await db.WorkflowInstances.Include(x => x.Steps).SingleAsync(x => x.Id == data.InstanceId);
            var expected = action == "reject" ? WorkflowInstanceStatus.Rejected : WorkflowInstanceStatus.RevisionRequested;
            Assert.Equal(expected, instance.Status); Assert.NotNull(instance.CompletedAt);
            Assert.Equal(2, instance.Steps.Count(x => x.Status == WorkflowStepStatus.Cancelled));
            Assert.Equal(0, instance.Steps.Count(x => x.Status == WorkflowStepStatus.Pending));
            var contract = (await db.Contracts.FindAsync(data.EntityId))!;
            Assert.Equal(expected.ToString(), contract.Status.ToString()); Assert.Equal("Lý do đầy đủ", contract.CancelledReason);
            Assert.Equal(3, await db.WorkflowHistory.CountAsync(x => x.InstanceId == data.InstanceId));
            Assert.False(db.Database.HasPendingModelChanges()); Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        }
    }

    [PostgresWorkflowFact]
    public async Task Addendum_UsesExistingTask54Adapter_InSameTransaction()
    {
        using var client = fixture.Factory.CreateClient(); var data = await WorkflowDecisionTestData.SeedAsync(Services, count: 1, addendum: true);
        WorkflowInboxTestData.Authenticate(client, Services, data.Actor);
        var response = await WorkflowDecisionTestData.PostAsync(client, data, "request-revision");
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        using var scope = Services.CreateScope();
        Assert.Equal(ContractStatus.RevisionRequested, (await scope.ServiceProvider.GetRequiredService<QtkdDbContext>().ContractAddenda.FindAsync(data.EntityId))!.Status);
    }

    [PostgresWorkflowFact]
    public async Task FailureAfterTask54Save_RollsBackContractWorkflowStepsAndHistory()
    {
        using var client = fixture.Factory.CreateClient(); var data = await WorkflowDecisionTestData.SeedAsync(Services, count: 1);
        fixture.Factory.OutcomeFailures.FailOnce(data.EntityId);
        WorkflowInboxTestData.Authenticate(client, Services, data.Actor);
        Assert.Equal(HttpStatusCode.InternalServerError, (await WorkflowDecisionTestData.PostAsync(client, data, "approve")).StatusCode);
        await AssertUnchangedAsync(data);
        var retry = await WorkflowDecisionTestData.PostAsync(client, data, "approve");
        Assert.True(retry.StatusCode == HttpStatusCode.OK, await retry.Content.ReadAsStringAsync());
    }

    [PostgresWorkflowFact]
    public async Task FailedSecondWorkflowSave_RollsBackRetiredPendingAndDecisionHistory()
    {
        using var client = fixture.Factory.CreateClient(); var data = await WorkflowDecisionTestData.SeedAsync(Services);
        fixture.Factory.Writes.FailNextActivationWithRealForeignKeyViolation();
        WorkflowInboxTestData.Authenticate(client, Services, data.Actor);
        Assert.Equal(HttpStatusCode.Conflict, (await WorkflowDecisionTestData.PostAsync(client, data, "approve")).StatusCode);
        await AssertUnchangedAsync(data);
    }

    [PostgresWorkflowFact]
    public async Task ConcurrentApproveAndReject_ExactlyOneWins_WithNoDuplicateHistoryOrPending()
    {
        using var first = fixture.Factory.CreateClient(); using var second = fixture.Factory.CreateClient();
        var data = await WorkflowDecisionTestData.SeedAsync(Services, count: 2);
        WorkflowInboxTestData.Authenticate(first, Services, data.Actor); WorkflowInboxTestData.Authenticate(second, Services, data.Actor);
        var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var t1 = Task.Run(async () => { await startGate.Task; return await WorkflowDecisionTestData.PostAsync(first, data, "approve"); });
        var t2 = Task.Run(async () => { await startGate.Task; return await WorkflowDecisionTestData.PostAsync(second, data, "reject"); });
        startGate.SetResult();
        var responses = await Task.WhenAll(t1, t2);
        Assert.Equal(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }, responses.Select(x => x.StatusCode).Order());
        using var scope = Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
        Assert.Equal(1, await db.WorkflowHistory.CountAsync(x => x.InstanceId == data.InstanceId && x.Action != WorkflowAction.Cancel));
        Assert.InRange(await db.WorkflowStepInstances.CountAsync(x => x.InstanceId == data.InstanceId && x.Status == WorkflowStepStatus.Pending), 0, 1);
        var instance = await db.WorkflowInstances.FindAsync(data.InstanceId);
        var contract = await db.Contracts.FindAsync(data.EntityId);
        Assert.Equal(instance!.Status == WorkflowInstanceStatus.Running ? ContractStatus.UnderReview : ContractStatus.Rejected, contract!.Status);
    }

    [PostgresWorkflowFact]
    public async Task ConcurrentApprovals_SameActorOnNextStep_CannotAdvanceTwice()
    {
        using var first = fixture.Factory.CreateClient(); using var second = fixture.Factory.CreateClient();
        var data = await WorkflowDecisionTestData.SeedAsync(Services, count: 2, sameActorNext: true);
        WorkflowInboxTestData.Authenticate(first, Services, data.Actor); WorkflowInboxTestData.Authenticate(second, Services, data.Actor);
        var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var t1 = Task.Run(async () => { await startGate.Task; return await WorkflowDecisionTestData.PostAsync(first, data, "approve"); });
        var t2 = Task.Run(async () => { await startGate.Task; return await WorkflowDecisionTestData.PostAsync(second, data, "approve"); });
        startGate.SetResult();
        var responses = await Task.WhenAll(t1, t2);
        Assert.Equal(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }, responses.Select(x => x.StatusCode).Order());
        using var scope = Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
        var instance = await db.WorkflowInstances.Include(x => x.Steps).SingleAsync(x => x.Id == data.InstanceId);
        Assert.Equal(WorkflowInstanceStatus.Running, instance.Status); Assert.Equal(2, instance.CurrentStepOrder);
        Assert.Equal(WorkflowStepStatus.Pending, instance.Steps.Single(x => x.Id == data.StepIds[1]).Status);
        Assert.Equal(1, await db.WorkflowHistory.CountAsync(x => x.InstanceId == data.InstanceId));
    }

    [PostgresWorkflowFact]
    public async Task MissingNextAssigneeAndWrongActorOrMissingReason_DoNotConsumeStep()
    {
        using var client = fixture.Factory.CreateClient(); var data = await WorkflowDecisionTestData.SeedAsync(Services, count: 2);
        using (var scope = Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
            var nextDefinition = await db.WorkflowStepDefinitions.SingleAsync(x => x.DefinitionId == data.DefinitionId && x.StepOrder == 2);
            nextDefinition.AssigneeType = AssigneeType.RoleInDepartment; nextDefinition.AssigneeUserId = null;
            nextDefinition.AssigneeRoleId = QtkdDataSeeder.Ids.RoleDirector; nextDefinition.AssigneeDepartmentId = QtkdDataSeeder.Ids.DeptKhaiThac;
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await WorkflowDecisionTestData.PostAsync(client, data, "approve")).StatusCode);
        WorkflowInboxTestData.Authenticate(client, Services, data.NextActor, "ADMIN");
        Assert.Equal(HttpStatusCode.Forbidden, (await WorkflowDecisionTestData.PostAsync(client, data, "approve")).StatusCode);
        WorkflowInboxTestData.Authenticate(client, Services, data.Actor);
        Assert.Equal(HttpStatusCode.BadRequest, (await WorkflowDecisionTestData.PostAsync(client, data, "reject", comment: " ")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await WorkflowDecisionTestData.PostAsync(client, data, "approve")).StatusCode);
        await AssertUnchangedAsync(data);
    }

    private async Task AssertUnchangedAsync(DecisionData data)
    {
        using var scope = Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
        var instance = await db.WorkflowInstances.Include(x => x.Steps).SingleAsync(x => x.Id == data.InstanceId);
        Assert.Equal(WorkflowInstanceStatus.Running, instance.Status); Assert.Equal(1, instance.CurrentStepOrder); Assert.Null(instance.CompletedAt);
        Assert.Equal(WorkflowStepStatus.Pending, instance.Steps.Single(x => x.Id == data.StepIds[0]).Status);
        Assert.All(instance.Steps.Where(x => x.StepOrder > 1), x => Assert.Equal(WorkflowStepStatus.Waiting, x.Status));
        Assert.All(instance.Steps, x => { Assert.Null(x.ActedAt); Assert.Null(x.ActedByUserId); });
        Assert.Equal(0, await db.WorkflowHistory.CountAsync(x => x.InstanceId == data.InstanceId));
        if (data.EntityType == "Contract") Assert.Equal(ContractStatus.UnderReview, (await db.Contracts.FindAsync(data.EntityId))!.Status);
    }

    [PostgresWorkflowFact]
    public async Task FullContractFlow_Task47Task46Task67Task53Task54_CompletesAllThreeSteps()
    {
        using var client = fixture.Factory.CreateClient();
        var contractId = await WorkflowSubmissionTestData.ContractAsync(Services);
        WorkflowSubmissionTestData.AuthenticatedClient(client, Services);
        var submittedResponse = await WorkflowSubmissionTestData.PostAsync(client, contractId, "full53-" + Guid.NewGuid());
        Assert.True(submittedResponse.StatusCode == HttpStatusCode.OK, await submittedResponse.Content.ReadAsStringAsync());
        var submitted = (await submittedResponse.Content.ReadFromJsonAsync<ContractSubmitResultDto>())!;
        for (var order = 1; order <= 3; order++)
        {
            Guid stepId, assignee;
            using (var scope = Services.CreateScope())
            {
                var pending = await scope.ServiceProvider.GetRequiredService<QtkdDbContext>().WorkflowStepInstances
                    .SingleAsync(x => x.InstanceId == submitted.WorkflowInstanceId && x.Status == WorkflowStepStatus.Pending);
                Assert.Equal(order, pending.StepOrder); stepId = pending.Id; assignee = pending.AssigneeUserId;
            }
            WorkflowInboxTestData.Authenticate(client, Services, assignee);
            var response = await client.PostAsJsonAsync($"/api/v1/workflow/{submitted.WorkflowInstanceId}/approve", new { stepInstanceId = stepId, comment = "Duyệt bước " + order });
            Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
            var result = (await response.Content.ReadFromJsonAsync<WorkflowDecisionResultDto>())!;
            Assert.Equal(order < 3 ? "Running" : "Approved", result.WorkflowStatus);
        }
        using var verify = Services.CreateScope(); var db = verify.ServiceProvider.GetRequiredService<QtkdDbContext>();
        Assert.Equal(ContractStatus.Approved, (await db.Contracts.FindAsync(contractId))!.Status);
        Assert.Equal(3, await db.WorkflowStepInstances.CountAsync(x => x.InstanceId == submitted.WorkflowInstanceId && x.Status == WorkflowStepStatus.Approved));
        Assert.Equal(4, await db.WorkflowHistory.CountAsync(x => x.InstanceId == submitted.WorkflowInstanceId));
    }

    [PostgresWorkflowFact]
    public async Task RevisionAllowsNewSubmissionWithNewKey_WhileRejectedDocumentRemainsTerminal()
    {
        using var client = fixture.Factory.CreateClient();
        foreach (var action in new[] { "request-revision", "reject" })
        {
            var contractId = await WorkflowSubmissionTestData.ContractAsync(Services);
            WorkflowSubmissionTestData.AuthenticatedClient(client, Services);
            var submittedResponse = await WorkflowSubmissionTestData.PostAsync(client, contractId, "first53-" + Guid.NewGuid());
            var submitted = (await submittedResponse.Content.ReadFromJsonAsync<ContractSubmitResultDto>())!;
            Guid stepId;
            using (var scope = Services.CreateScope()) stepId = await scope.ServiceProvider.GetRequiredService<QtkdDbContext>().WorkflowStepInstances
                .Where(x => x.InstanceId == submitted.WorkflowInstanceId && x.Status == WorkflowStepStatus.Pending).Select(x => x.Id).SingleAsync();
            WorkflowInboxTestData.Authenticate(client, Services, submitted.CurrentAssigneeUserId);
            var decision = await client.PostAsJsonAsync($"/api/v1/workflow/{submitted.WorkflowInstanceId}/{action}", new { stepInstanceId = stepId, comment = "Lý do" });
            Assert.True(decision.StatusCode == HttpStatusCode.OK, await decision.Content.ReadAsStringAsync());
            WorkflowSubmissionTestData.AuthenticatedClient(client, Services);
            var retry = await WorkflowSubmissionTestData.PostAsync(client, contractId, "new53-" + Guid.NewGuid());
            Assert.Equal(action == "reject" ? HttpStatusCode.Conflict : HttpStatusCode.OK, retry.StatusCode);
            if (action != "reject")
                Assert.NotEqual(submitted.WorkflowInstanceId, (await retry.Content.ReadFromJsonAsync<ContractSubmitResultDto>())!.WorkflowInstanceId);
        }
    }

    [PostgresWorkflowFact]
    public async Task MigrationUpgradesExistingPendingData_AndPermitsCancelledWithoutLosingRows()
    {
        var isolated = new PostgresWorkflowFixture(); await isolated.InitializeAsync();
        try
        {
            var options = new DbContextOptionsBuilder<QtkdDbContext>();
            PostgresDbContextOptions.Configure(options, isolated.ConnectionString, "public");
            await using var db = new QtkdDbContext(options.Options);
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync("20261202124823_HardenWorkflowSchemaConstraints");
            await QtkdDataSeeder.SeedAsync(db);
            var definition = await db.WorkflowDefinitions.Include(x => x.Steps).SingleAsync(x => x.Id == QtkdDataSeeder.Ids.WorkflowContractApproval);
            var instance = new WorkflowInstance { DefinitionId = definition.Id, EntityId = Guid.NewGuid(), StartedByUserId = QtkdDataSeeder.Ids.UserNvKinhDoanh,
                Steps = [new WorkflowStepInstance { StepDefinitionId = definition.Steps.Single(x => x.StepOrder == 1).Id,
                    StepOrder = 1, AssigneeUserId = QtkdDataSeeder.Ids.UserTpKinhDoanh, Status = WorkflowStepStatus.Pending }] };
            db.WorkflowInstances.Add(instance); await db.SaveChangesAsync();
            await migrator.MigrateAsync();
            db.ChangeTracker.Clear();
            var retained = await db.WorkflowInstances.Include(x => x.Steps).SingleAsync(x => x.Id == instance.Id);
            Assert.Equal(WorkflowStepStatus.Pending, retained.Steps.Single().Status);
            retained.Steps.Single().Status = WorkflowStepStatus.Cancelled; retained.Status = WorkflowInstanceStatus.Cancelled;
            await db.SaveChangesAsync();
            Assert.Equal(1, await db.WorkflowInstances.CountAsync(x => x.Id == instance.Id));
            Assert.Empty(await db.Database.GetPendingMigrationsAsync()); Assert.False(db.Database.HasPendingModelChanges());
        }
        finally { await isolated.DisposeAsync(); }
    }
}
