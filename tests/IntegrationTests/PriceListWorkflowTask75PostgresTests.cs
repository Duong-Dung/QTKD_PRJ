using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Qtkd.Api.Persistence;
using Qtkd.BuildingBlocks.Common;
using Qtkd.BuildingBlocks.Persistence;
using Qtkd.BuildingBlocks.Workflow;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Contracts.Persistence;
using Qtkd.Modules.Identity.Persistence;
using Qtkd.Modules.Identity.Services;
using Qtkd.Modules.Pricing.Entities;
using Qtkd.Modules.Pricing.Persistence;
using Qtkd.Modules.Workflow.DTOs;
using Qtkd.Modules.Workflow.Entities;
using Qtkd.Modules.Workflow.Persistence;

namespace Qtkd.IntegrationTests;

public sealed class Task75PostgresFactAttribute : FactAttribute
{
    public Task75PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TASK75_POSTGRES_CONNECTION")))
            Skip = "Set TASK75_POSTGRES_CONNECTION to run the real PriceList workflow tests.";
    }
}
public sealed class Task75PostgresTheoryAttribute : TheoryAttribute
{
    public Task75PostgresTheoryAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TASK75_POSTGRES_CONNECTION")))
            Skip = "Set TASK75_POSTGRES_CONNECTION to run the real PriceList workflow tests.";
    }
}

public sealed class PriceListWriteFailure : SaveChangesInterceptor
{
    public PriceListStatus? FailAfterStatus { get; set; }
    public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken ct = default)
    {
        if (FailAfterStatus.HasValue && eventData.Context!.ChangeTracker.Entries<PriceList>().Any(x => x.Entity.Status == FailAfterStatus))
        { FailAfterStatus = null; throw new InvalidOperationException("Injected failure after PriceList SaveChanges"); }
        return ValueTask.FromResult(result);
    }
}

public sealed class Task75PostgresFactory(string connection) : WebApplicationFactory<Program>
{
    public PriceListWriteFailure Failures { get; } = new();
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("Database:MigrateOnStartup", "true"); builder.UseSetting("Database:SeedOnStartup", "true");
        builder.ConfigureTestServices(services =>
        {
            services.AddDbContext<QtkdDbContext>(o => PostgresDbContextOptions.Configure(o, connection, "public"));
            services.AddDbContext<ContractsDbContext>(o => PostgresDbContextOptions.Configure(o, connection));
            services.AddDbContext<IdentityDbContext>(o => PostgresDbContextOptions.Configure(o, connection));
            services.AddDbContext<WorkflowDbContext>(o => PostgresDbContextOptions.Configure(o, connection, "public"));
            services.AddDbContext<PricingDbContext>(o => { PostgresDbContextOptions.Configure(o, connection, "public"); o.AddInterceptors(Failures); });
        });
    }
}

public sealed class Task75PostgresFixture : IAsyncLifetime
{
    public Task75PostgresFactory Factory { get; private set; } = null!;
    private string adminConnection = "";
    private readonly string databaseName = "qtkd_task75_test_" + Guid.NewGuid().ToString("N");
    public async Task InitializeAsync()
    {
        var supplied = Environment.GetEnvironmentVariable("TASK75_POSTGRES_CONNECTION");
        if (string.IsNullOrWhiteSpace(supplied)) return;
        var connection = new NpgsqlConnectionStringBuilder(supplied) { Database = "postgres", Pooling = false };
        adminConnection = connection.ConnectionString;
        await using var admin = new NpgsqlConnection(adminConnection); await admin.OpenAsync();
        await using var command = new NpgsqlCommand($"CREATE DATABASE \"{databaseName}\"", admin); await command.ExecuteNonQueryAsync();
        connection.Database = databaseName; Factory = new Task75PostgresFactory(connection.ConnectionString);
    }
    public async Task DisposeAsync()
    {
        if (Factory != null) await Factory.DisposeAsync();
        if (adminConnection.Length == 0) return;
        if (!databaseName.StartsWith("qtkd_task75_test_", StringComparison.Ordinal)) throw new InvalidOperationException();
        await using var admin = new NpgsqlConnection(adminConnection); await admin.OpenAsync();
        await using var command = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{databaseName}\" WITH (FORCE)", admin); await command.ExecuteNonQueryAsync();
    }
}

[Trait("Database", "PostgreSQL")]
public class PriceListWorkflowTask75PostgresTests(Task75PostgresFixture fixture) : IClassFixture<Task75PostgresFixture>
{
    private static string SubmitUrl(Guid id) => $"/api/v1/pricing/price-lists/{id}/submit";
    private HttpClient Client(Guid? actorId = null)
    {
        var client = fixture.Factory.CreateClient();
        if (actorId.HasValue)
        {
            using var scope = fixture.Factory.Services.CreateScope();
            var user = scope.ServiceProvider.GetRequiredService<IdentityDbContext>().Users.Single(x => x.Id == actorId);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
                scope.ServiceProvider.GetRequiredService<IJwtTokenService>().GenerateAccessToken(user, [], []));
        }
        return client;
    }
    private async Task<PriceList> DraftAsync(bool empty = false)
    {
        using var scope = fixture.Factory.Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
        var contract = new Contract { Code = "C75-" + Guid.NewGuid().ToString("N")[..20], Title = "TASK-75 contract",
            CustomerId = QtkdDataSeeder.Ids.CustomerBienDong, OwnerUserId = QtkdDataSeeder.Ids.UserNvKinhDoanh,
            Status = ContractStatus.Approved, EffectiveFrom = new(2026, 1, 1), EffectiveTo = new(2026, 12, 31) };
        var service = await db.ServiceCatalogItems.FirstAsync();
        var price = new PriceList { Code = "P75-" + Guid.NewGuid().ToString("N")[..20], Name = "TASK-75 draft",
            ContractId = contract.Id, ValidFrom = contract.EffectiveFrom, ValidTo = contract.EffectiveTo,
            CreatedBy = QtkdDataSeeder.Ids.UserTpKinhDoanh };
        if (!empty) price.Items.Add(new() { ServiceCatalogItemId = service.Id, ServiceCode = service.Code, ServiceName = service.Name,
            UnitOfMeasureId = service.UnitOfMeasureId, Unit = "TEST", UnitPrice = 100 });
        db.Contracts.Add(contract); db.PriceLists.Add(price); await db.SaveChangesAsync(); return price;
    }
    private static async Task<HttpResponseMessage> SubmitAsync(HttpClient client, Guid priceId, string key)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, SubmitUrl(priceId)) { Content = JsonContent.Create(new { comment = "Gửi duyệt bảng giá" }) };
        message.Headers.Add("Idempotency-Key", key); return await client.SendAsync(message);
    }
    private async Task<WorkflowSubmissionResult> StartAsync(Guid priceId, string? key = null)
    {
        using var sender = Client(QtkdDataSeeder.Ids.UserTpKinhDoanh);
        var response = await SubmitAsync(sender, priceId, key ?? Guid.NewGuid().ToString());
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<WorkflowSubmissionResult>())!;
    }
    private async Task<(Guid Id, Guid Actor)> PendingAsync(Guid instanceId)
    {
        using var scope = fixture.Factory.Services.CreateScope();
        var step = await scope.ServiceProvider.GetRequiredService<QtkdDbContext>().WorkflowStepInstances
            .SingleAsync(x => x.InstanceId == instanceId && x.Status == WorkflowStepStatus.Pending);
        return (step.Id, step.AssigneeUserId);
    }
    private async Task<HttpResponseMessage> DecideAsync(Guid instanceId, string action, string? comment = null)
    {
        var pending = await PendingAsync(instanceId); using var reviewer = Client(pending.Actor);
        return await reviewer.PostAsJsonAsync($"/api/v1/workflow/{instanceId}/{action}", new { stepInstanceId = pending.Id, comment });
    }
    private async Task<PriceList> ReadPriceAsync(Guid id)
    {
        using var scope = fixture.Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<QtkdDbContext>().PriceLists.AsNoTracking().SingleAsync(x => x.Id == id);
    }

    [Task75PostgresFact]
    public async Task SeedIsIdempotent_AndUsesSalesManagerThenDirectorByRoleAndDepartment()
    {
        using var client = Client(); using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
        await QtkdDataSeeder.SeedAsync(db); await QtkdDataSeeder.SeedAsync(db);
        var definition = await db.WorkflowDefinitions.Include(x => x.Steps).SingleAsync(x => x.Code == "PRICELIST_APPROVAL");
        Assert.True(definition.IsActive); Assert.Equal(2, definition.Steps.Count);
        var steps = definition.Steps.OrderBy(x => x.StepOrder).ToArray();
        Assert.All(steps, x => Assert.Equal(AssigneeType.RoleInDepartment, x.AssigneeType));
        Assert.Equal(QtkdDataSeeder.Ids.RoleManager, steps[0].AssigneeRoleId); Assert.Equal(QtkdDataSeeder.Ids.DeptKinhDoanh, steps[0].AssigneeDepartmentId);
        Assert.Equal(QtkdDataSeeder.Ids.RoleDirector, steps[1].AssigneeRoleId); Assert.Equal(QtkdDataSeeder.Ids.DeptBanGiamDoc, steps[1].AssigneeDepartmentId);
        Assert.False(db.Database.HasPendingModelChanges()); Assert.Empty(await db.Database.GetPendingMigrationsAsync());
    }

    [Task75PostgresFact]
    public async Task SubmitInboxApproveTwoSteps_AndReplayAfterApproval_DoesNotResetDocument()
    {
        using var sender = Client(QtkdDataSeeder.Ids.UserTpKinhDoanh); var price = await DraftAsync(); var key = Guid.NewGuid().ToString();
        var started = await StartAsync(price.Id, key);
        Assert.Equal(PriceListStatus.Submitted, (await ReadPriceAsync(price.Id)).Status);
        using var assignee = Client(started.CurrentAssigneeUserId);
        var inbox = await assignee.GetFromJsonAsync<PagedResult<WorkflowInboxItemDto>>("/api/v1/workflow/inbox?entityType=PriceList");
        var item = Assert.Single(inbox!.Items, x => x.EntityId == price.Id);
        Assert.True(item.DocumentSummaryAvailable); Assert.Equal(price.Code, item.EntityCode); Assert.Equal(price.ContractId, item.ContractId);
        var pending = await PendingAsync(started.WorkflowInstanceId);
        using var admin = Client(QtkdDataSeeder.Ids.UserAdmin);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsJsonAsync($"/api/v1/workflow/{started.WorkflowInstanceId}/approve", new { stepInstanceId = pending.Id })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await DecideAsync(started.WorkflowInstanceId, "approve")).StatusCode);
        Assert.Equal(QtkdDataSeeder.Ids.UserGiamDoc, (await PendingAsync(started.WorkflowInstanceId)).Actor);
        Assert.Equal(HttpStatusCode.OK, (await DecideAsync(started.WorkflowInstanceId, "approve")).StatusCode);
        Assert.Equal(PriceListStatus.Approved, (await ReadPriceAsync(price.Id)).Status); // TASK-76 owns Effective.
        var replay = await SubmitAsync(sender, price.Id, key);
        Assert.True((await replay.Content.ReadFromJsonAsync<WorkflowSubmissionResult>())!.IsIdempotentReplay);
        Assert.Equal(PriceListStatus.Approved, (await ReadPriceAsync(price.Id)).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await SubmitAsync(sender, price.Id, Guid.NewGuid().ToString())).StatusCode);
        using var scope = fixture.Factory.Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
        Assert.Equal(1, await db.WorkflowInstances.CountAsync(x => x.EntityId == price.Id));
        Assert.Equal(3, await db.WorkflowHistory.CountAsync(x => x.InstanceId == started.WorkflowInstanceId));
        Assert.Equal(HttpStatusCode.OK, (await sender.GetAsync($"/api/v1/workflow/PriceList/{price.Id}/timeline")).StatusCode);
    }

    [Task75PostgresTheory]
    [InlineData("reject", WorkflowInstanceStatus.Rejected)] [InlineData("request-revision", WorkflowInstanceStatus.RevisionRequested)]
    public async Task NegativeOutcome_RequiresReason_ThenAllowsResubmission(string action, WorkflowInstanceStatus expected)
    {
        var price = await DraftAsync(); var first = await StartAsync(price.Id);
        Assert.Equal(HttpStatusCode.BadRequest, (await DecideAsync(first.WorkflowInstanceId, action)).StatusCode);
        var reason = new string('x', 700);
        Assert.Equal(HttpStatusCode.OK, (await DecideAsync(first.WorkflowInstanceId, action, reason)).StatusCode);
        var rejected = await ReadPriceAsync(price.Id); Assert.Equal(PriceListStatus.Rejected, rejected.Status); Assert.Equal(500, rejected.RejectionReason!.Length);
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
            Assert.Equal(expected, (await db.WorkflowInstances.SingleAsync(x => x.Id == first.WorkflowInstanceId)).Status);
            Assert.Contains(await db.WorkflowHistory.Where(x => x.InstanceId == first.WorkflowInstanceId).ToListAsync(), x => x.Comment == reason);
            Assert.Equal(1, await db.WorkflowStepInstances.CountAsync(x => x.InstanceId == first.WorkflowInstanceId && x.Status == WorkflowStepStatus.Cancelled));
            // Test data preparation only. Editing via API remains TASK-69 and is not implemented here.
            (await db.PriceItems.FirstAsync(x => x.PriceListId == price.Id)).UnitPrice = 200; await db.SaveChangesAsync();
        }
        var second = await StartAsync(price.Id); Assert.NotEqual(first.WorkflowInstanceId, second.WorkflowInstanceId);
        Assert.Null((await ReadPriceAsync(price.Id)).RejectionReason);
        Assert.Equal(HttpStatusCode.OK, (await DecideAsync(second.WorkflowInstanceId, "approve")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await DecideAsync(second.WorkflowInstanceId, "approve")).StatusCode);
        Assert.Equal(PriceListStatus.Approved, (await ReadPriceAsync(price.Id)).Status);
    }

    [Task75PostgresFact]
    public async Task FailedSubmissionOrOutcome_RollsBackWorkflowPriceAndIdempotencyTogether()
    {
        var price = await DraftAsync(); var key = Guid.NewGuid().ToString(); using var sender = Client(QtkdDataSeeder.Ids.UserTpKinhDoanh);
        fixture.Factory.Failures.FailAfterStatus = PriceListStatus.Submitted;
        Assert.Equal(HttpStatusCode.InternalServerError, (await SubmitAsync(sender, price.Id, key)).StatusCode);
        Assert.Equal(PriceListStatus.Draft, (await ReadPriceAsync(price.Id)).Status);
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
            Assert.False(await db.WorkflowInstances.AnyAsync(x => x.EntityId == price.Id)); Assert.False(await db.IdempotencyRecords.AnyAsync(x => x.IdempotencyKey == key));
        }
        var started = await StartAsync(price.Id, key);
        Assert.Equal(HttpStatusCode.OK, (await DecideAsync(started.WorkflowInstanceId, "approve")).StatusCode);
        var directorStep = await PendingAsync(started.WorkflowInstanceId);
        fixture.Factory.Failures.FailAfterStatus = PriceListStatus.Approved;
        Assert.Equal(HttpStatusCode.InternalServerError, (await DecideAsync(started.WorkflowInstanceId, "approve")).StatusCode);
        Assert.Equal(PriceListStatus.Submitted, (await ReadPriceAsync(price.Id)).Status);
        Assert.Equal(directorStep, await PendingAsync(started.WorkflowInstanceId));
        using (var scope = fixture.Factory.Services.CreateScope())
            Assert.Equal(2, await scope.ServiceProvider.GetRequiredService<QtkdDbContext>().WorkflowHistory.CountAsync(x => x.InstanceId == started.WorkflowInstanceId));
        Assert.Equal(HttpStatusCode.OK, (await DecideAsync(started.WorkflowInstanceId, "approve")).StatusCode);
    }

    [Task75PostgresFact]
    public async Task UnauthorizedAndInvalidDocuments_DoNotLeaveOrphanWorkflows()
    {
        var price = await DraftAsync(empty: true); using var anonymous = Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await SubmitAsync(anonymous, price.Id, Guid.NewGuid().ToString())).StatusCode);
        using var staff = Client(QtkdDataSeeder.Ids.UserNvKinhDoanh);
        Assert.Equal(HttpStatusCode.Forbidden, (await SubmitAsync(staff, price.Id, Guid.NewGuid().ToString())).StatusCode);
        using var sender = Client(QtkdDataSeeder.Ids.UserTpKinhDoanh);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SubmitAsync(sender, price.Id, Guid.NewGuid().ToString())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SubmitAsync(sender, Guid.NewGuid(), Guid.NewGuid().ToString())).StatusCode);
        using var scope = fixture.Factory.Services.CreateScope();
        Assert.False(await scope.ServiceProvider.GetRequiredService<QtkdDbContext>().WorkflowInstances.AnyAsync(x => x.EntityId == price.Id));
    }

    [Task75PostgresTheory]
    [InlineData(true)] [InlineData(false)]
    public async Task ConcurrentSubmissions_CreateOnlyOneRun(bool sameKey)
    {
        var price = await DraftAsync(); using var sender = Client(QtkdDataSeeder.Ids.UserTpKinhDoanh); var key = Guid.NewGuid().ToString();
        var responses = await Task.WhenAll(SubmitAsync(sender, price.Id, key), SubmitAsync(sender, price.Id, sameKey ? key : Guid.NewGuid().ToString()));
        Assert.Equal(sameKey ? 2 : 1, responses.Count(x => x.StatusCode == HttpStatusCode.OK));
        if (!sameKey) Assert.Single(responses, x => x.StatusCode == HttpStatusCode.Conflict);
        using var scope = fixture.Factory.Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
        Assert.Equal(1, await db.WorkflowInstances.CountAsync(x => x.EntityId == price.Id));
        Assert.Equal(PriceListStatus.Submitted, (await ReadPriceAsync(price.Id)).Status);
    }
}
