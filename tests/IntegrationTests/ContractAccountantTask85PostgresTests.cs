using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Qtkd.Api.Persistence;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Contracts.Accountants;
using Qtkd.Modules.Contracts.DTOs;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Identity.Entities;
using Qtkd.Modules.Identity.Persistence;
using Qtkd.Modules.Identity.Services;
using Qtkd.TestSupport;

namespace Qtkd.IntegrationTests;

public sealed class Task85PostgresFactAttribute : FactAttribute
{
    public Task85PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TASK85_POSTGRES_CONNECTION")))
            Skip = "Set TASK85_POSTGRES_CONNECTION to run independent TASK-85 PostgreSQL integration tests.";
    }
}

public sealed class Task85PostgresFixture : IAsyncLifetime
{
    public Task78ProductionFactory Factory { get; private set; } = null!;
    private string adminConnection = "";
    private readonly string databaseName = "qtkd_task85_test_" + Guid.NewGuid().ToString("N");
    public async Task InitializeAsync()
    {
        var supplied = Environment.GetEnvironmentVariable("TASK85_POSTGRES_CONNECTION");
        if (string.IsNullOrWhiteSpace(supplied)) return;
        var connection = new NpgsqlConnectionStringBuilder(supplied) { Database = "postgres", Pooling = false };
        adminConnection = connection.ConnectionString;
        await using var admin = new NpgsqlConnection(adminConnection); await admin.OpenAsync();
        await using var command = new NpgsqlCommand($"CREATE DATABASE \"{databaseName}\"", admin); await command.ExecuteNonQueryAsync();
        connection.Database = databaseName;
        Factory = new Task78ProductionFactory(connection.ConnectionString);
    }
    public async Task DisposeAsync()
    {
        if (Factory != null) await Factory.DisposeAsync();
        if (adminConnection.Length == 0) return;
        if (!databaseName.StartsWith("qtkd_task85_test_", StringComparison.Ordinal)) throw new InvalidOperationException();
        await using var admin = new NpgsqlConnection(adminConnection); await admin.OpenAsync();
        await using var command = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{databaseName}\" WITH (FORCE)", admin); await command.ExecuteNonQueryAsync();
    }
}

[Trait("Database", "PostgreSQL")]
public class ContractAccountantTask85PostgresTests(Task85PostgresFixture fixture) : IClassFixture<Task85PostgresFixture>
{
    private static string Url(Guid contractId) => $"/api/v1/contracts/{contractId}/accountant";
    private static void Authenticate(WebApplicationFactory<Program> factory, HttpClient client, Guid actorId, bool spoofAdminClaims = false)
    {
        using var scope = factory.Services.CreateScope();
        var user = scope.ServiceProvider.GetRequiredService<IdentityDbContext>().Users.Single(x => x.Id == actorId);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            scope.ServiceProvider.GetRequiredService<IJwtTokenService>().GenerateAccessToken(user,
                spoofAdminClaims ? ["ADMIN"] : [], spoofAdminClaims ? ["contract.assign_accountant"] : []));
    }

    private sealed record TestData(Guid ContractId, Guid AccountantId, Guid OtherAccountantId);
    private static async Task<TestData> PrepareAsync(WebApplicationFactory<Program> factory)
    {
        using var scope = factory.Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
        User Accountant() => new()
        {
            Username = "t85_" + Guid.NewGuid().ToString("N")[..16], FullName = "TASK-85 test accountant",
            Email = Guid.NewGuid().ToString("N") + "@test.local", PasswordHash = "test-only-no-login",
            DepartmentId = QtkdDataSeeder.Ids.DeptKeToan,
            UserRoles = [new() { RoleId = QtkdDataSeeder.Ids.RoleStaff }]
        };
        var first = Accountant(); var second = Accountant(); db.Users.AddRange(first, second);
        var contract = new Contract { Code = "T85-" + Guid.NewGuid().ToString("N")[..20], Title = "TASK-85 isolated contract",
            CustomerId = await db.Customers.Select(x => x.Id).FirstAsync(), OwnerUserId = QtkdDataSeeder.Ids.UserNvKinhDoanh,
            Status = ContractStatus.Approved, EffectiveFrom = new(2026, 1, 1), EffectiveTo = new(2026, 12, 31) };
        db.Contracts.Add(contract); await db.SaveChangesAsync(); return new(contract.Id, first.Id, second.Id);
    }

    private WebApplicationFactory<Program> WithStore(Task85TestAccountantStore store) => fixture.Factory.WithWebHostBuilder(builder =>
        builder.ConfigureTestServices(services => services.AddSingleton<IContractAccountantStore>(store)));

    [Task85PostgresFact]
    public async Task RuntimeWithoutTask84_ValidatesRightsAndInput_AndFailsClosed()
    {
        using var client = fixture.Factory.CreateClient(); var data = await PrepareAsync(fixture.Factory); var url = Url(data.ContractId);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PutAsJsonAsync(url, new { paymentOwnerUserId = data.AccountantId })).StatusCode);
        Authenticate(fixture.Factory, client, QtkdDataSeeder.Ids.UserNvKhaiThac, spoofAdminClaims: true);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync(url, new { paymentOwnerUserId = data.AccountantId })).StatusCode);
        Authenticate(fixture.Factory, client, QtkdDataSeeder.Ids.UserAdmin);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(url, new { paymentOwnerUserId = Guid.Empty })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PutAsJsonAsync(url, new { paymentOwnerUserId = Guid.NewGuid() })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(url, new { paymentOwnerUserId = QtkdDataSeeder.Ids.UserNvKhaiThac })).StatusCode);
        var response = await client.PutAsJsonAsync(url, new { paymentOwnerUserId = data.AccountantId });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("CONTRACT_ACCOUNTANT_DEPENDENCY_NOT_READY", await response.Content.ReadAsStringAsync());
        Assert.Contains("/api/v1/contracts/{contractId}/accountant", await client.GetStringAsync("/swagger/v1/swagger.json"));
        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
        Assert.False(db.Database.HasPendingModelChanges()); Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        await Assert.ThrowsAsync<ConflictException>(() => scope.ServiceProvider.GetRequiredService<IContractPaymentOwnerGuard>()
            .AcquireForStatementAsync(data.ContractId, data.AccountantId));
    }

    [Task85PostgresFact]
    public async Task AdminAndAccountingManager_AssignAndReplace_AndAuditRealActorAndUtcTime()
    {
        var store = new Task85TestAccountantStore(); await using var factory = WithStore(store);
        using var client = factory.CreateClient(); var data = await PrepareAsync(factory); var url = Url(data.ContractId);
        Authenticate(factory, client, QtkdDataSeeder.Ids.UserAdmin);
        var first = await client.PutAsJsonAsync(url, new { paymentOwnerUserId = data.AccountantId,
            actorId = Guid.NewGuid(), assignedAt = "2000-01-01T00:00:00Z" }); // Actor/time cannot be supplied by the caller.
        Assert.True(first.StatusCode == HttpStatusCode.OK, await first.Content.ReadAsStringAsync());
        var assigned = (await first.Content.ReadFromJsonAsync<ContractAccountantDto>())!;
        Assert.Equal(QtkdDataSeeder.Ids.UserAdmin, assigned.AssignedBy); Assert.Equal(TimeSpan.Zero, assigned.AssignedAt!.Value.Offset);
        Authenticate(factory, client, QtkdDataSeeder.Ids.UserTpKetoan);
        var replacement = await client.PutAsJsonAsync(url, new { paymentOwnerUserId = data.OtherAccountantId });
        Assert.Equal(HttpStatusCode.OK, replacement.StatusCode);
        Assert.Equal(QtkdDataSeeder.Ids.UserTpKetoan, (await replacement.Content.ReadFromJsonAsync<ContractAccountantDto>())!.AssignedBy);
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(url, new { paymentOwnerUserId = data.OtherAccountantId })).StatusCode);
        Assert.Equal(2, store.Audits.Count);
        var audit = store.Audits.Last(); Assert.Equal("AssignAccountant", audit.Action);
        Assert.Equal(QtkdDataSeeder.Ids.UserTpKetoan.ToString(), audit.Actor); Assert.NotEmpty(audit.CorrelationId!);
        Assert.Equal(data.AccountantId, JsonDocument.Parse(audit.BeforeJson!).RootElement.GetProperty("paymentOwnerUserId").GetGuid());
        Assert.Equal(data.OtherAccountantId, JsonDocument.Parse(audit.AfterJson!).RootElement.GetProperty("paymentOwnerUserId").GetGuid());
        Assert.Equal(0, store.ActiveLeases);
    }

    [Task85PostgresFact]
    public async Task AuditFailureAndStaleContract_ProduceErrorsWithoutReplacingOwner()
    {
        var store = new Task85TestAccountantStore(); await using var factory = WithStore(store);
        using var client = factory.CreateClient(); var data = await PrepareAsync(factory); var url = Url(data.ContractId);
        Authenticate(factory, client, QtkdDataSeeder.Ids.UserAdmin);
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(url, new { paymentOwnerUserId = data.AccountantId })).StatusCode);
        store.FailAudit = true;
        Assert.Equal(HttpStatusCode.InternalServerError, (await client.PutAsJsonAsync(url, new { paymentOwnerUserId = data.OtherAccountantId })).StatusCode);
        store.FailAudit = false; store.FailConcurrency = true;
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync(url, new { paymentOwnerUserId = data.OtherAccountantId })).StatusCode);
        Assert.Equal(data.AccountantId, store.Assignments[data.ContractId].PaymentOwnerUserId); Assert.Single(store.Audits); Assert.Equal(0, store.ActiveLeases);
    }

    [Task85PostgresFact]
    public async Task ContractAndTargetAreRecheckedAfterAcquiringAssignmentLease()
    {
        var store = new Task85TestAccountantStore(); await using var factory = WithStore(store);
        using var client = factory.CreateClient(); var data = await PrepareAsync(factory);
        Authenticate(factory, client, QtkdDataSeeder.Ids.UserAdmin);
        store.BeforeAcquire = () =>
        {
            using var scope = factory.Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
            db.Contracts.Single(x => x.Id == data.ContractId).Status = ContractStatus.Draft; db.SaveChanges();
        };
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync(Url(data.ContractId), new { paymentOwnerUserId = data.AccountantId })).StatusCode);
        store.BeforeAcquire = () =>
        {
            using var scope = factory.Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
            db.Users.Single(x => x.Id == data.AccountantId).IsActive = false; db.SaveChanges();
        };
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
            db.Contracts.Single(x => x.Id == data.ContractId).Status = ContractStatus.Approved; db.SaveChanges();
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(Url(data.ContractId), new { paymentOwnerUserId = data.AccountantId })).StatusCode);
        Assert.Empty(store.Assignments); Assert.Empty(store.Audits); Assert.Equal(0, store.ActiveLeases);
    }

    [Task85PostgresFact]
    public async Task PaymentGuardBlocksMissingOrWrongOwner_AndPreventsConcurrentReassignmentWhileLeaseIsHeld()
    {
        var store = new Task85TestAccountantStore(); await using var factory = WithStore(store);
        using var client = factory.CreateClient(); var data = await PrepareAsync(factory);
        Authenticate(factory, client, QtkdDataSeeder.Ids.UserAdmin);
        using var scope = factory.Services.CreateScope(); var guard = scope.ServiceProvider.GetRequiredService<IContractPaymentOwnerGuard>();
        var missing = await Assert.ThrowsAsync<ConflictException>(() => guard.AcquireForStatementAsync(data.ContractId, data.AccountantId));
        Assert.Contains("CONTRACT_ACCOUNTANT_REQUIRED", missing.Message);
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(Url(data.ContractId), new { paymentOwnerUserId = data.AccountantId })).StatusCode);
        await Assert.ThrowsAsync<ForbiddenException>(() => guard.AcquireForStatementAsync(data.ContractId, data.OtherAccountantId));
        var lease = await guard.AcquireForStatementAsync(data.ContractId, data.AccountantId);
        Task<HttpResponseMessage>? replacement = null;
        try
        {
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            store.BeforeAcquire = () => entered.TrySetResult();
            replacement = client.PutAsJsonAsync(Url(data.ContractId), new { paymentOwnerUserId = data.OtherAccountantId });
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.False(replacement.IsCompleted);
        }
        finally { await lease.DisposeAsync(); }
        Assert.Equal(HttpStatusCode.OK, (await replacement!.WaitAsync(TimeSpan.FromSeconds(15))).StatusCode);
        await Assert.ThrowsAsync<ForbiddenException>(() => guard.AcquireForStatementAsync(data.ContractId, data.AccountantId));
        await using (await guard.AcquireForStatementAsync(data.ContractId, data.OtherAccountantId)) Assert.Equal(1, store.ActiveLeases);
        Assert.Equal(0, store.ActiveLeases);
    }
}
