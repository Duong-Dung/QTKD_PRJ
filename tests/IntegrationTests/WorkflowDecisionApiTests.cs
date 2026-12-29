using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Qtkd.Api.Persistence;
using Qtkd.BuildingBlocks.Common;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Identity.Entities;
using Qtkd.Modules.Workflow.DTOs;
using Qtkd.Modules.Workflow.Entities;

namespace Qtkd.IntegrationTests;

public class WorkflowDecisionApiTests(QtkdWebApplicationFactory factory) : IClassFixture<QtkdWebApplicationFactory>
{
    [Fact]
    public async Task ApproveMiddle_UsesFrozenDefinitionAndTask67_UpdatesBothUsersInbox()
    {
        using var client = factory.CreateClient(); var data = await WorkflowDecisionTestData.SeedAsync(factory.Services);
        WorkflowInboxTestData.Authenticate(client, factory.Services, data.Actor);
        var response = await WorkflowDecisionTestData.PostAsync(client, data, "approve");
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var result = (await response.Content.ReadFromJsonAsync<WorkflowDecisionResultDto>())!;
        Assert.Equal("Running", result.WorkflowStatus); Assert.Equal(data.NextActor, result.CurrentAssigneeUserId); Assert.Equal(data.StepIds[1], result.CurrentStepInstanceId);
        Assert.Equal(2, result.CurrentStepOrder);
        var oldInbox = (await client.GetFromJsonAsync<PagedResult<WorkflowInboxItemDto>>("/api/v1/workflow/inbox?pageSize=100"))!;
        Assert.DoesNotContain(oldInbox.Items, x => x.WorkflowInstanceId == data.InstanceId);
        WorkflowInboxTestData.Authenticate(client, factory.Services, data.NextActor);
        var newInbox = (await client.GetFromJsonAsync<PagedResult<WorkflowInboxItemDto>>("/api/v1/workflow/inbox?pageSize=100"))!;
        Assert.Contains(newInbox.Items, x => x.StepInstanceId == data.StepIds[1]);
        using var scope = factory.Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
        Assert.Equal(ContractStatus.UnderReview, (await db.Contracts.FindAsync(data.EntityId))!.Status);
    }

    [Fact]
    public async Task ApproveLast_SyncsContractThroughExistingTask54()
    {
        using var client = factory.CreateClient(); var data = await WorkflowDecisionTestData.SeedAsync(factory.Services, count: 1, futureEffective: true);
        WorkflowInboxTestData.Authenticate(client, factory.Services, data.Actor);
        var response = await WorkflowDecisionTestData.PostAsync(client, data, "approve", comment: null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = (await response.Content.ReadFromJsonAsync<WorkflowDecisionResultDto>())!;
        Assert.Equal("Approved", result.WorkflowStatus); Assert.Null(result.CurrentAssigneeUserId); Assert.NotNull(result.CompletedAt);
        using var scope = factory.Services.CreateScope();
        Assert.Equal(ContractStatus.Approved, (await scope.ServiceProvider.GetRequiredService<QtkdDbContext>().Contracts.FindAsync(data.EntityId))!.Status);
    }

    [Theory]
    [InlineData("reject", WorkflowInstanceStatus.Rejected, ContractStatus.Rejected, WorkflowAction.Reject)]
    [InlineData("request-revision", WorkflowInstanceStatus.RevisionRequested, ContractStatus.RevisionRequested, WorkflowAction.RequestRevision)]
    public async Task ExplicitNegativeAction_SyncsReasonAndCancelsRemainingSteps(string action, WorkflowInstanceStatus status, ContractStatus contractStatus, WorkflowAction historyAction)
    {
        using var client = factory.CreateClient(); var data = await WorkflowDecisionTestData.SeedAsync(factory.Services);
        WorkflowInboxTestData.Authenticate(client, factory.Services, data.Actor);
        var response = await WorkflowDecisionTestData.PostAsync(client, data, action);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var scope = factory.Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
        Assert.Equal(status, (await db.WorkflowInstances.FindAsync(data.InstanceId))!.Status);
        Assert.Equal(2, await db.WorkflowStepInstances.CountAsync(x => x.InstanceId == data.InstanceId && x.Status == WorkflowStepStatus.Cancelled));
        var contract = (await db.Contracts.FindAsync(data.EntityId))!;
        Assert.Equal(contractStatus, contract.Status); Assert.Equal("Lý do xử lý", contract.CancelledReason);
        Assert.Equal(1, await db.WorkflowHistory.CountAsync(x => x.InstanceId == data.InstanceId && x.Action == historyAction));
        Assert.Equal(2, await db.WorkflowHistory.CountAsync(x => x.InstanceId == data.InstanceId && x.Action == WorkflowAction.Cancel));
        Assert.Equal(HttpStatusCode.Conflict, (await WorkflowDecisionTestData.PostAsync(client, data, action)).StatusCode);
    }

    [Theory]
    [InlineData("approve")]
    [InlineData("reject")]
    [InlineData("request-revision")]
    public async Task EveryAction_RequiresJwtAndExactAssignee_EvenForAdmin(string action)
    {
        using var client = factory.CreateClient(); var data = await WorkflowDecisionTestData.SeedAsync(factory.Services);
        Assert.Equal(HttpStatusCode.Unauthorized, (await WorkflowDecisionTestData.PostAsync(client, data, action)).StatusCode);
        WorkflowInboxTestData.Authenticate(client, factory.Services, data.NextActor);
        Assert.Equal(HttpStatusCode.Forbidden, (await WorkflowDecisionTestData.PostAsync(client, data, action)).StatusCode);
        WorkflowInboxTestData.Authenticate(client, factory.Services, data.NextActor, "ADMIN");
        Assert.Equal(HttpStatusCode.Forbidden, (await WorkflowDecisionTestData.PostAsync(client, data, action)).StatusCode);
        using var scope = factory.Services.CreateScope();
        Assert.Equal(0, await scope.ServiceProvider.GetRequiredService<QtkdDbContext>().WorkflowHistory.CountAsync(x => x.InstanceId == data.InstanceId));
    }

    [Theory]
    [InlineData("reject", null)]
    [InlineData("reject", " ")]
    [InlineData("request-revision", "")]
    [InlineData("request-revision", " \t ")]
    public async Task ReasonIsRequiredForBothNegativeActions(string action, string? reason)
    {
        using var client = factory.CreateClient(); var data = await WorkflowDecisionTestData.SeedAsync(factory.Services);
        WorkflowInboxTestData.Authenticate(client, factory.Services, data.Actor);
        Assert.Equal(HttpStatusCode.BadRequest, (await WorkflowDecisionTestData.PostAsync(client, data, action, comment: reason)).StatusCode);
    }

    [Theory]
    [InlineData("missingStep")]
    [InlineData("emptyStep")]
    [InlineData("longComment")]
    [InlineData("spoofActor")]
    public async Task InvalidOrSpoofedBody_Returns400(string scenario)
    {
        using var client = factory.CreateClient(); var data = await WorkflowDecisionTestData.SeedAsync(factory.Services);
        WorkflowInboxTestData.Authenticate(client, factory.Services, data.Actor);
        var body = new JsonObject { ["stepInstanceId"] = data.StepIds[0].ToString(), ["comment"] = "Test" };
        if (scenario == "missingStep") body.Remove("stepInstanceId");
        if (scenario == "emptyStep") body["stepInstanceId"] = Guid.Empty.ToString();
        if (scenario == "longComment") body["comment"] = new string('x', 1001);
        if (scenario == "spoofActor") body["actorUserId"] = data.Actor.ToString();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync($"/api/v1/workflow/{data.InstanceId}/approve", body)).StatusCode);
    }

    [Fact]
    public async Task WrongStepIdOrOldRequest_CannotSkipOrReapplyDecision()
    {
        using var client = factory.CreateClient(); var data = await WorkflowDecisionTestData.SeedAsync(factory.Services, sameActorNext: true);
        WorkflowInboxTestData.Authenticate(client, factory.Services, data.Actor);
        Assert.Equal(HttpStatusCode.Conflict, (await WorkflowDecisionTestData.PostAsync(client, data, "approve", step: data.StepIds[1])).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await WorkflowDecisionTestData.PostAsync(client, data, "approve", step: Guid.NewGuid())).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await WorkflowDecisionTestData.PostAsync(client, data, "approve")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await WorkflowDecisionTestData.PostAsync(client, data, "approve")).StatusCode);
    }

    [Fact]
    public async Task SignedInvalidSubjectAndLockedUser_CannotAct()
    {
        using var client = factory.CreateClient(); var data = await WorkflowDecisionTestData.SeedAsync(factory.Services);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", WorkflowInboxTestData.SignedSubject(factory.Services, "not-a-guid"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await WorkflowDecisionTestData.PostAsync(client, data, "approve")).StatusCode);
        Guid locked;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
            var user = new User { Username = "locked53_" + Guid.NewGuid().ToString("N"), Email = Guid.NewGuid().ToString("N") + "@test.local",
                FullName = "Locked", PasswordHash = "unused", DepartmentId = QtkdDataSeeder.Ids.DeptKinhDoanh, IsActive = false };
            db.Users.Add(user); await db.SaveChangesAsync(); locked = user.Id;
        }
        WorkflowInboxTestData.Authenticate(client, factory.Services, locked, "ADMIN");
        Assert.Equal(HttpStatusCode.Forbidden, (await WorkflowDecisionTestData.PostAsync(client, data, "approve")).StatusCode);
    }
}
