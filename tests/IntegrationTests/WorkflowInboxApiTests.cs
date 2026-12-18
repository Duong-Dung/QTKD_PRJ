using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Qtkd.Api.Persistence;
using Qtkd.BuildingBlocks.Common;
using Qtkd.Modules.Workflow.DTOs;

namespace Qtkd.IntegrationTests;

public class WorkflowInboxApiTests(QtkdWebApplicationFactory factory) : IClassFixture<QtkdWebApplicationFactory>
{
    private const string Url = "/api/v1/workflow/inbox";

    [Fact]
    public async Task Inbox_OnlyReturnsAssignedCurrentPendingRunningSteps_AndAccurateSummaries()
    {
        using var client = factory.CreateClient();
        var data = await WorkflowInboxTestData.SeedAsync(factory.Services);
        WorkflowInboxTestData.Authenticate(client, factory.Services, data.ReviewerA);
        var page = (await client.GetFromJsonAsync<PagedResult<WorkflowInboxItemDto>>(Url))!;
        Assert.Equal(2, page.TotalCount); Assert.Equal(20, page.PageSize); Assert.Equal(1, page.PageIndex);
        Assert.Equal(new[] { data.ContractStepId, data.AddendumStepId }.Order(), page.Items.Select(x => x.StepInstanceId).Order());
        var contract = page.Items.Single(x => x.EntityType == "Contract");
        Assert.Equal(data.ContractCode, contract.ContractCode); Assert.Equal(data.ContractCode, contract.EntityCode);
        var addendum = page.Items.Single(x => x.EntityType == "Addendum");
        Assert.Equal(data.AddendumCode, addendum.EntityCode); Assert.Equal(data.ParentContractCode, addendum.ContractCode);
        Assert.Equal(data.ParentContractId, addendum.ContractId);
        Assert.All(page.Items, x =>
        {
            Assert.True(x.DocumentSummaryAvailable); Assert.Equal(data.CustomerId, x.CustomerId); Assert.Equal(data.CustomerName, x.CustomerName);
            Assert.Equal(data.SenderId, x.SubmittedByUserId); Assert.Equal(data.SenderName, x.SubmittedByFullName);
            Assert.Equal("Pending", x.Status); Assert.Equal(1, x.StepOrder);
        });
        WorkflowInboxTestData.Authenticate(client, factory.Services, data.ReviewerB);
        var other = (await client.GetFromJsonAsync<PagedResult<WorkflowInboxItemDto>>(Url))!;
        Assert.Equal(1, other.TotalCount);
        Assert.DoesNotContain(other.Items, x => page.Items.Any(y => y.StepInstanceId == x.StepInstanceId));
        WorkflowInboxTestData.Authenticate(client, factory.Services, data.ReviewerA, "ADMIN");
        Assert.Equal(2, (await client.GetFromJsonAsync<PagedResult<WorkflowInboxItemDto>>(Url))!.TotalCount);
    }

    [Fact]
    public async Task FilterAndPagination_UseFilteredTotal_AndHaveStableOrder()
    {
        using var client = factory.CreateClient(); var data = await WorkflowInboxTestData.SeedAsync(factory.Services);
        WorkflowInboxTestData.Authenticate(client, factory.Services, data.ReviewerA, "STAFF");
        var first = (await client.GetFromJsonAsync<PagedResult<WorkflowInboxItemDto>>(Url + "?pageSize=1&pageIndex=1"))!;
        var second = (await client.GetFromJsonAsync<PagedResult<WorkflowInboxItemDto>>(Url + "?pageSize=1&pageIndex=2"))!;
        Assert.Equal(2, first.TotalCount); Assert.Equal(2, first.TotalPages); Assert.True(first.HasNextPage); Assert.True(second.HasPreviousPage);
        Assert.NotEqual(Assert.Single(first.Items).StepInstanceId, Assert.Single(second.Items).StepInstanceId);
        var again = (await client.GetFromJsonAsync<PagedResult<WorkflowInboxItemDto>>(Url + "?pageSize=1"))!;
        Assert.Equal(first.Items[0].StepInstanceId, again.Items[0].StepInstanceId);
        var filtered = (await client.GetFromJsonAsync<PagedResult<WorkflowInboxItemDto>>(Url + "?entityType=Addendum&pageSize=1"))!;
        Assert.Equal(1, filtered.TotalCount); Assert.Equal(data.AddendumId, Assert.Single(filtered.Items).EntityId);
        var beyond = (await client.GetFromJsonAsync<PagedResult<WorkflowInboxItemDto>>(Url + "?pageIndex=99"))!;
        Assert.Empty(beyond.Items); Assert.Equal(2, beyond.TotalCount);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("badToken")]
    [InlineData("expired")]
    [InlineData("emptySubject")]
    [InlineData("invalidSubject")]
    public async Task AuthenticationFailures_Return401(string scenario)
    {
        using var client = factory.CreateClient();
        if (scenario != "missing")
        {
            var token = scenario == "badToken" ? "invalid-token" : WorkflowInboxTestData.SignedSubject(factory.Services,
                scenario == "invalidSubject" ? "not-a-guid" : scenario == "emptySubject" ? Guid.Empty.ToString() : Guid.NewGuid().ToString(), scenario == "expired");
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Url)).StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingOrLockedIdentity_Returns403EvenWithAdminJwt(bool locked)
    {
        using var client = factory.CreateClient(); var data = await WorkflowInboxTestData.SeedAsync(factory.Services);
        if (locked)
        {
            using var scope = factory.Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
            (await db.Users.SingleAsync(x => x.Id == data.ReviewerA)).IsActive = false; await db.SaveChangesAsync();
        }
        WorkflowInboxTestData.Authenticate(client, factory.Services, locked ? data.ReviewerA : Guid.NewGuid(), "ADMIN");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(Url)).StatusCode);
    }

    [Theory]
    [InlineData("pageIndex=0")]
    [InlineData("pageIndex=abc")]
    [InlineData("pageSize=0")]
    [InlineData("pageSize=101")]
    [InlineData("pageIndex=2147483647&pageSize=100")]
    [InlineData("entityType=Other")]
    [InlineData("userId=019318a0-0100-7000-8000-000000000100")]
    [InlineData("assigneeUserId=019318a0-0100-7000-8000-000000000100")]
    public async Task InvalidOrSpoofedQuery_Returns400(string query)
    {
        using var client = factory.CreateClient();
        WorkflowInboxTestData.Authenticate(client, factory.Services, QtkdDataSeeder.Ids.UserAdmin, "ADMIN");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(Url + "?" + query)).StatusCode);
    }

    [Fact]
    public async Task EmptyInbox_Returns200WithEmptyItemsAndZeroTotal()
    {
        using var client = factory.CreateClient(); var data = await WorkflowInboxTestData.SeedAsync(factory.Services);
        WorkflowInboxTestData.Authenticate(client, factory.Services, data.SenderId, "STAFF");
        var page = (await client.GetFromJsonAsync<PagedResult<WorkflowInboxItemDto>>(Url))!;
        Assert.Empty(page.Items); Assert.Equal(0, page.TotalCount); Assert.Equal(0, page.TotalPages);
    }
}
