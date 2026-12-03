using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Qtkd.Api.Persistence;
using Qtkd.BuildingBlocks.Common;
using Qtkd.BuildingBlocks.Workflow;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Workflow.DTOs;
using Qtkd.Modules.Workflow.Entities;

namespace Qtkd.IntegrationTests;

[Trait("Database", "PostgreSQL")]
[Trait("Task", "51")]
public class WorkflowInboxPostgresTests(PostgresWorkflowFixture fixture) : IClassFixture<PostgresWorkflowFixture>
{
    private const string Url = "/api/v1/workflow/inbox";

    [PostgresWorkflowFact]
    public async Task Inbox_IsolatesUsersAndStateInSql_AndJoinsContractAddendumCustomerAndSender()
    {
        using var client = fixture.Factory.CreateClient(); var data = await WorkflowInboxTestData.SeedAsync(fixture.Factory.Services);
        WorkflowInboxTestData.Authenticate(client, fixture.Factory.Services, data.ReviewerA);
        var page = (await client.GetFromJsonAsync<PagedResult<WorkflowInboxItemDto>>(Url))!;
        Assert.Equal(2, page.TotalCount); Assert.Equal(2, page.Items.Count);
        var contract = page.Items.Single(x => x.EntityType == "Contract");
        var addendum = page.Items.Single(x => x.EntityType == "Addendum");
        Assert.Equal(data.ContractStepId, contract.StepInstanceId);
        Assert.Equal(data.ContractCode, contract.ContractCode); Assert.Equal(data.ContractCode, contract.EntityCode);
        Assert.Equal(data.AddendumId, addendum.EntityId); Assert.Equal(data.AddendumCode, addendum.EntityCode);
        Assert.Equal(data.ParentContractId, addendum.ContractId); Assert.Equal(data.ParentContractCode, addendum.ContractCode);
        Assert.All(page.Items, x =>
        {
            Assert.True(x.DocumentSummaryAvailable); Assert.Equal(data.CustomerName, x.CustomerName); Assert.Equal(data.CustomerId, x.CustomerId);
            Assert.Equal(data.SenderId, x.SubmittedByUserId); Assert.Equal(data.SenderName, x.SubmittedByFullName);
            Assert.Equal(new DateTimeOffset(2026, 12, 3, 8, 0, 0, TimeSpan.Zero), x.SubmittedAt);
        });
        WorkflowInboxTestData.Authenticate(client, fixture.Factory.Services, data.ReviewerB);
        var other = (await client.GetFromJsonAsync<PagedResult<WorkflowInboxItemDto>>(Url))!;
        Assert.Equal(1, other.TotalCount);
        Assert.DoesNotContain(other.Items, x => page.Items.Any(y => y.WorkflowInstanceId == x.WorkflowInstanceId));
        WorkflowInboxTestData.Authenticate(client, fixture.Factory.Services, data.ReviewerA, "ADMIN");
        Assert.Equal(2, (await client.GetFromJsonAsync<PagedResult<WorkflowInboxItemDto>>(Url))!.TotalCount);
    }

    [PostgresWorkflowFact]
    public async Task PaginationAndFilter_AreStableWithEqualTimestamps_AndCountOnlyVisibleMatches()
    {
        using var client = fixture.Factory.CreateClient(); var data = await WorkflowInboxTestData.SeedAsync(fixture.Factory.Services);
        WorkflowInboxTestData.Authenticate(client, fixture.Factory.Services, data.ReviewerA, "STAFF");
        var first = (await client.GetFromJsonAsync<PagedResult<WorkflowInboxItemDto>>(Url + "?pageSize=1"))!;
        var second = (await client.GetFromJsonAsync<PagedResult<WorkflowInboxItemDto>>(Url + "?pageSize=1&pageIndex=2"))!;
        Assert.Equal(2, first.TotalCount); Assert.Equal(2, second.TotalPages);
        Assert.Equal(new[] { data.ContractStepId, data.AddendumStepId }.Order(), new[] { first.Items.Single().StepInstanceId, second.Items.Single().StepInstanceId }.Order());
        Assert.Equal(first.Items[0].StepInstanceId, (await client.GetFromJsonAsync<PagedResult<WorkflowInboxItemDto>>(Url + "?pageSize=1"))!.Items[0].StepInstanceId);
        var filtered = (await client.GetFromJsonAsync<PagedResult<WorkflowInboxItemDto>>(Url + "?entityType=Addendum"))!;
        Assert.Equal(1, filtered.TotalCount); Assert.Equal(data.AddendumId, filtered.Items.Single().EntityId);
        var beyond = (await client.GetFromJsonAsync<PagedResult<WorkflowInboxItemDto>>(Url + "?pageIndex=99"))!;
        Assert.Empty(beyond.Items); Assert.Equal(2, beyond.TotalCount);
    }

    [PostgresWorkflowFact]
    public async Task ReadQueriesStayBounded_AsPageGrows_NoNPlusOne()
    {
        using var client = fixture.Factory.CreateClient(); var data = await WorkflowInboxTestData.SeedAsync(fixture.Factory.Services);
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
            var source = await db.WorkflowStepInstances.Include(x => x.Instance).SingleAsync(x => x.Id == data.ContractStepId);
            for (var i = 0; i < 18; i++)
            {
                var contract = new Contract { Code = "IN51-" + Guid.NewGuid().ToString("N")[..16], Title = "Query count test", CustomerId = data.CustomerId,
                    OwnerUserId = data.SenderId, EffectiveFrom = new DateOnly(2026, 1, 1), EffectiveTo = new DateOnly(2027, 1, 1) };
                db.Contracts.Add(contract);
                db.WorkflowInstances.Add(new WorkflowInstance { DefinitionId = source.Instance!.DefinitionId, EntityType = WorkflowEntityType.Contract,
                    EntityId = contract.Id, StartedByUserId = data.SenderId,
                    Steps = [new WorkflowStepInstance { StepDefinitionId = source.StepDefinitionId, StepOrder = 1, AssigneeUserId = data.ReviewerA, Status = WorkflowStepStatus.Pending }] });
            }
            await db.SaveChangesAsync();
        }
        WorkflowInboxTestData.Authenticate(client, fixture.Factory.Services, data.ReviewerA);
        fixture.Factory.Reads.Reset();
        var small = (await client.GetFromJsonAsync<PagedResult<WorkflowInboxItemDto>>(Url + "?pageSize=1"))!;
        var smallQueries = fixture.Factory.Reads.Count;
        fixture.Factory.Reads.Reset();
        var large = (await client.GetFromJsonAsync<PagedResult<WorkflowInboxItemDto>>(Url + "?pageSize=100"))!;
        var largeQueries = fixture.Factory.Reads.Count;
        Assert.Equal(20, large.TotalCount); Assert.Equal(20, large.Items.Count); Assert.Single(small.Items);
        Assert.InRange(smallQueries, 1, 6); Assert.InRange(largeQueries, 1, 6);
        Assert.True(largeQueries <= smallQueries + 1, $"Queries grew from {smallQueries} to {largeQueries}");
    }

    [PostgresWorkflowFact]
    public async Task UnsupportedTypeAndMissingDocument_DoNotBorrowMetadataFromAnotherType()
    {
        using var client = fixture.Factory.CreateClient(); var data = await WorkflowInboxTestData.SeedAsync(fixture.Factory.Services);
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
            var source = await db.WorkflowStepInstances.Include(x => x.Instance).SingleAsync(x => x.Id == data.ContractStepId);
            foreach (var type in new[] { WorkflowEntityType.PriceList, WorkflowEntityType.PaymentStatement, WorkflowEntityType.Contract })
                db.WorkflowInstances.Add(new WorkflowInstance { DefinitionId = source.Instance!.DefinitionId, EntityType = type,
                    EntityId = type == WorkflowEntityType.Contract ? Guid.NewGuid() : data.ContractId, StartedByUserId = data.SenderId,
                    Steps = [new WorkflowStepInstance { StepDefinitionId = source.StepDefinitionId, StepOrder = 1, AssigneeUserId = data.ReviewerA, Status = WorkflowStepStatus.Pending }] });
            await db.SaveChangesAsync();
        }
        WorkflowInboxTestData.Authenticate(client, fixture.Factory.Services, data.ReviewerA);
        var page = (await client.GetFromJsonAsync<PagedResult<WorkflowInboxItemDto>>(Url))!;
        Assert.Equal(5, page.TotalCount);
        Assert.All(page.Items.Where(x => !x.DocumentSummaryAvailable), x =>
        {
            Assert.Null(x.ContractCode); Assert.Null(x.ContractId); Assert.Null(x.EntityCode); Assert.Null(x.CustomerName);
            Assert.Equal(data.SenderName, x.SubmittedByFullName);
        });
        Assert.Equal(3, page.Items.Count(x => !x.DocumentSummaryAvailable));
        Assert.Equal(1, (await client.GetFromJsonAsync<PagedResult<WorkflowInboxItemDto>>(Url + "?entityType=PriceList"))!.TotalCount);
    }

    [PostgresWorkflowFact]
    public async Task AuthenticationAndQuerySpoofingCannotExposeOtherUsersInbox()
    {
        using var client = fixture.Factory.CreateClient(); var data = await WorkflowInboxTestData.SeedAsync(fixture.Factory.Services);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Url)).StatusCode);
        WorkflowInboxTestData.Authenticate(client, fixture.Factory.Services, data.ReviewerA);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(Url + "?userId=" + data.ReviewerB)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(Url + "?entityType=Other")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(Url + "?pageSize=101")).StatusCode);
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
            (await db.Users.SingleAsync(x => x.Id == data.ReviewerA)).IsActive = false; await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(Url)).StatusCode);
        WorkflowInboxTestData.Authenticate(client, fixture.Factory.Services, Guid.NewGuid(), "ADMIN");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(Url)).StatusCode);
    }

    [PostgresWorkflowFact]
    public async Task InboxConsumesInstanceAndAssigneeActuallyCreatedByTask46AndTask67()
    {
        using var client = fixture.Factory.CreateClient();
        var contractId = await WorkflowSubmissionTestData.ContractAsync(fixture.Factory.Services);
        WorkflowSubmissionResult submitted;
        using (var scope = fixture.Factory.Services.CreateScope())
            submitted = await scope.ServiceProvider.GetRequiredService<IWorkflowSubmissionClient>().SubmitAsync(
                new("Contract", contractId, QtkdDataSeeder.Ids.UserNvKinhDoanh, "inbox51-" + Guid.NewGuid()));
        WorkflowInboxTestData.Authenticate(client, fixture.Factory.Services, submitted.CurrentAssigneeUserId);
        var page = (await client.GetFromJsonAsync<PagedResult<WorkflowInboxItemDto>>(Url))!;
        var item = Assert.Single(page.Items, x => x.WorkflowInstanceId == submitted.WorkflowInstanceId);
        Assert.Equal(contractId, item.EntityId); Assert.Equal(1, item.StepOrder); Assert.True(item.DocumentSummaryAvailable);
        Assert.Equal(QtkdDataSeeder.Ids.UserNvKinhDoanh, item.SubmittedByUserId);
        Assert.Equal(1, await CountPendingAsync(submitted.WorkflowInstanceId));
    }

    private async Task<int> CountPendingAsync(Guid id)
    {
        using var scope = fixture.Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<QtkdDbContext>().WorkflowStepInstances.CountAsync(x => x.InstanceId == id && x.Status == WorkflowStepStatus.Pending);
    }
}
