using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Qtkd.Api.Persistence;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Identity.Persistence;
using Qtkd.Modules.Identity.Services;
using Qtkd.Modules.Pricing.Entities;
using Qtkd.Modules.Production.DTOs;
using Qtkd.Modules.Production.Periods;
using Qtkd.Modules.Production.Persistence;
using Qtkd.TestSupport;

namespace Qtkd.IntegrationTests;

public sealed class Task82PostgresFactAttribute : FactAttribute
{
    public Task82PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TASK82_POSTGRES_CONNECTION")))
            Skip = "Set TASK82_POSTGRES_CONNECTION to run the independent TASK-82 PostgreSQL integration tests.";
    }
}

public sealed class Task82PostgresFixture : IAsyncLifetime
{
    public Task78ProductionFactory Factory { get; private set; } = null!;
    public string ConnectionString { get; private set; } = "";
    private string adminConnection = "";
    private readonly string databaseName = "qtkd_task82_test_" + Guid.NewGuid().ToString("N");

    public async Task InitializeAsync()
    {
        var supplied = Environment.GetEnvironmentVariable("TASK82_POSTGRES_CONNECTION");
        if (string.IsNullOrWhiteSpace(supplied)) return;
        var connection = new NpgsqlConnectionStringBuilder(supplied) { Database = "postgres", Pooling = false };
        adminConnection = connection.ConnectionString;
        await using var admin = new NpgsqlConnection(adminConnection);
        await admin.OpenAsync();
        await using var command = new NpgsqlCommand($"CREATE DATABASE \"{databaseName}\"", admin);
        await command.ExecuteNonQueryAsync();
        connection.Database = databaseName;
        ConnectionString = connection.ConnectionString;
        Factory = new Task78ProductionFactory(ConnectionString);
    }

    public async Task DisposeAsync()
    {
        if (Factory != null) await Factory.DisposeAsync();
        if (adminConnection.Length == 0) return;
        if (!databaseName.StartsWith("qtkd_task82_test_", StringComparison.Ordinal)) throw new InvalidOperationException();
        await using var admin = new NpgsqlConnection(adminConnection);
        await admin.OpenAsync();
        await using var command = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{databaseName}\" WITH (FORCE)", admin);
        await command.ExecuteNonQueryAsync();
    }
}

[Trait("Database", "PostgreSQL")]
public class ProductionTask82PostgresTests(Task82PostgresFixture fixture) : IClassFixture<Task82PostgresFixture>
{
    private static string Root(Guid contractId) => $"/api/v1/production/contracts/{contractId}/periods";
    private const string Records = "/api/v1/production/records";
    private static void Authenticate(WebApplicationFactory<Program> factory, HttpClient client, Guid actorId)
    {
        using var scope = factory.Services.CreateScope();
        var user = scope.ServiceProvider.GetRequiredService<IdentityDbContext>().Users.Single(x => x.Id == actorId);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            scope.ServiceProvider.GetRequiredService<IJwtTokenService>().GenerateAccessToken(user, [], []));
    }

    private static async Task<SaveProductionRecordRequest> PrepareAsync(WebApplicationFactory<Program> factory)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeBySystemTimeZoneId(DateTimeOffset.UtcNow, "Asia/Ho_Chi_Minh").DateTime);
        var contract = new Contract { Code = "T82-" + Guid.NewGuid().ToString("N")[..20], Title = "TASK-82 isolated contract",
            Status = ContractStatus.Active, EffectiveFrom = day.AddDays(-10), EffectiveTo = day.AddDays(10),
            CustomerId = await db.Customers.Select(x => x.Id).FirstAsync(), OwnerUserId = QtkdDataSeeder.Ids.UserNvKhaiThac };
        var catalog = await db.ServiceCatalogItems.FirstAsync();
        db.Contracts.Add(contract);
        db.PriceLists.Add(new PriceList { Code = "P82-" + Guid.NewGuid().ToString("N")[..20], Name = "TASK-82 test price",
            ContractId = contract.Id, ValidFrom = contract.EffectiveFrom, ValidTo = contract.EffectiveTo,
            Items = [new() { ServiceCatalogItemId = catalog.Id, ServiceCode = catalog.Code, ServiceName = catalog.Name,
                UnitOfMeasureId = catalog.UnitOfMeasureId, Unit = "TEST", UnitPrice = 1 }] });
        await db.SaveChangesAsync();
        return new() { ContractId = contract.Id, ServiceCatalogItemId = catalog.Id, UnitOfMeasureId = catalog.UnitOfMeasureId,
            OccurredOn = day, Quantity = 1 };
    }

    private Task82TestStore Store() => new() { ExternalLock = AcquirePostgresLeaseAsync };
    private async Task<IAsyncDisposable> AcquirePostgresLeaseAsync(IReadOnlyCollection<Guid> contractIds, CancellationToken ct)
    {
        var connection = new NpgsqlConnection(fixture.ConnectionString); // Pooling=false: dispose releases session locks.
        try
        {
            await connection.OpenAsync(ct);
            foreach (var contractId in contractIds.Distinct().Order())
            {
                await using var command = new NpgsqlCommand("SELECT pg_advisory_lock(hashtextextended(@contract, 82))", connection);
                command.Parameters.AddWithValue("contract", contractId.ToString());
                await command.ExecuteNonQueryAsync(ct);
            }
            return connection;
        }
        catch { await connection.DisposeAsync(); throw; }
    }

    [Task82PostgresFact]
    public async Task RuntimeDependencies_FailClosed_AndHttpValidationsAndRightsAreEnforced()
    {
        using var client = fixture.Factory.CreateClient();
        var record = await PrepareAsync(fixture.Factory);
        var root = Root(record.ContractId);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(root)).StatusCode);
        Authenticate(fixture.Factory, client, QtkdDataSeeder.Ids.UserAdmin);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(root, new { from = record.OccurredOn, to = record.OccurredOn })).StatusCode);
        Authenticate(fixture.Factory, client, QtkdDataSeeder.Ids.UserNvKhaiThac);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync($"{root}/{Guid.NewGuid()}/unlock", new { reason = "Correction" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(root, new { from = record.OccurredOn.AddDays(1), to = record.OccurredOn })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(root, new { from = "bad date", to = "bad date" })).StatusCode);
        var unavailable = await client.PostAsJsonAsync(root, new { from = record.OccurredOn, to = record.OccurredOn });
        Assert.Equal(HttpStatusCode.Conflict, unavailable.StatusCode);
        Assert.Contains("PRODUCTION_PERIOD_DEPENDENCY_NOT_READY", await unavailable.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(Records, record)).StatusCode);
        var swagger = await client.GetStringAsync("/swagger/v1/swagger.json");
        Assert.Contains("/api/v1/production/contracts/{contractId}/periods", swagger);
        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
        Assert.False(db.Database.HasPendingModelChanges());
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
    }

    [Task82PostgresFact]
    public async Task PeriodHttpFlow_ReusesTask78_BlocksAllClosedWrites_AndAuditsUnlock()
    {
        var store = Store(); var payments = new Task82TestPaymentGuard();
        await using var factory = fixture.Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        { services.AddSingleton<IProductionPeriodStore>(store); services.AddSingleton<IProductionPeriodPaymentGuard>(payments); }));
        using var client = factory.CreateClient();
        Authenticate(factory, client, QtkdDataSeeder.Ids.UserNvKhaiThac);
        var record = await PrepareAsync(factory); var root = Root(record.ContractId);
        var periodRequest = new { from = record.OccurredOn, to = record.OccurredOn.AddDays(1) };
        var created = await client.PostAsJsonAsync(root, periodRequest);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.NotNull(created.Headers.Location);
        var period = (await created.Content.ReadFromJsonAsync<ProductionPeriodDto>())!;
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(root, periodRequest)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync($"{root}/{period.Id}/close", null)).StatusCode); // Empty.
        var inserted = await client.PostAsJsonAsync(Records, record);
        Assert.True(inserted.StatusCode == HttpStatusCode.Created, await inserted.Content.ReadAsStringAsync());
        var saved = (await inserted.Content.ReadFromJsonAsync<ProductionRecordDto>())!;
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"{root}/{period.Id}/close", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(Records, record)).StatusCode);
        record.OccurredOn = record.OccurredOn.AddDays(2); // Moving OUT of a closed period must also fail.
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync($"{Records}/{saved.Id}", record)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"{Records}/{saved.Id}")).StatusCode);
        Assert.Single((await client.GetFromJsonAsync<ProductionPeriodDto[]>(root))!);
        Authenticate(factory, client, QtkdDataSeeder.Ids.UserAdmin); // Seeded unlock right; department restriction applies to manage only.
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync($"{root}/{period.Id}/unlock", new { reason = "  " })).StatusCode);
        payments.ActiveStatements.Add((record.ContractId, period.Id));
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync($"{root}/{period.Id}/unlock", new { reason = "Correction" })).StatusCode);
        payments.ActiveStatements.Clear();
        var unlocked = await client.PostAsJsonAsync($"{root}/{period.Id}/unlock", new { reason = "  Khách hàng xác nhận sửa  " });
        Assert.Equal(HttpStatusCode.OK, unlocked.StatusCode);
        var audit = store.Audits.Last();
        Assert.Equal("Unlocked", audit.Action); Assert.Equal(QtkdDataSeeder.Ids.UserAdmin, audit.ActorId);
        Assert.Equal("Khách hàng xác nhận sửa", audit.Reason); Assert.Equal(ProductionPeriodStatus.Closed, audit.Before!.Status);
        Authenticate(factory, client, QtkdDataSeeder.Ids.UserNvKhaiThac);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"{Records}/{saved.Id}")).StatusCode);
        Assert.Equal(0, store.ActiveLeases);
    }

    [Task82PostgresFact]
    public async Task MissingPaymentAdapter_AndAuditFailure_DoNotReopenPeriod()
    {
        var store = Store();
        await using var factory = fixture.Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddSingleton<IProductionPeriodStore>(store)));
        using var client = factory.CreateClient(); var record = await PrepareAsync(factory); var root = Root(record.ContractId);
        var period = new ProductionPeriodSnapshot(Guid.NewGuid(), record.ContractId, record.OccurredOn, record.OccurredOn,
            ProductionPeriodStatus.Closed, QtkdDataSeeder.Ids.UserNvKhaiThac, DateTimeOffset.UtcNow,
            QtkdDataSeeder.Ids.UserNvKhaiThac, DateTimeOffset.UtcNow);
        store.Periods[period.Id] = period;
        Authenticate(factory, client, QtkdDataSeeder.Ids.UserAdmin);
        var unavailable = await client.PostAsJsonAsync($"{root}/{period.Id}/unlock", new { reason = "Correction" });
        Assert.Equal(HttpStatusCode.Conflict, unavailable.StatusCode);
        Assert.Contains("PRODUCTION_PAYMENT_DEPENDENCY_NOT_READY", await unavailable.Content.ReadAsStringAsync());
        Assert.Equal(period, store.Periods[period.Id]); Assert.Empty(store.Audits);

        await using var auditFactory = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddSingleton<IProductionPeriodPaymentGuard>(new Task82TestPaymentGuard())));
        using var auditClient = auditFactory.CreateClient(); Authenticate(auditFactory, auditClient, QtkdDataSeeder.Ids.UserAdmin);
        store.FailNextAudit = true;
        Assert.Equal(HttpStatusCode.InternalServerError, (await auditClient.PostAsJsonAsync($"{root}/{period.Id}/unlock", new { reason = "Correction" })).StatusCode);
        Assert.Equal(period, store.Periods[period.Id]); Assert.Empty(store.Audits); Assert.Equal(0, store.ActiveLeases);
    }

    [Task82PostgresFact]
    public async Task ClosingWaitsForTask78WriteToCommit_AndThenBlocksFurtherWrites()
    {
        var store = Store(); var gate = new ProductionWriteGate();
        await using var factory = fixture.Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IProductionPeriodStore>(store);
            services.AddDbContext<ProductionDbContext>(options => options.AddInterceptors(gate));
        }));
        using var client = factory.CreateClient(); Authenticate(factory, client, QtkdDataSeeder.Ids.UserNvKhaiThac);
        var record = await PrepareAsync(factory); var root = Root(record.ContractId);
        var created = await client.PostAsJsonAsync(root, new { from = record.OccurredOn, to = record.OccurredOn });
        var period = (await created.Content.ReadFromJsonAsync<ProductionPeriodDto>())!;
        gate.Enabled = true;
        var writing = client.PostAsJsonAsync(Records, record);
        try
        {
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
            await using var probe = new NpgsqlConnection(fixture.ConnectionString); await probe.OpenAsync();
            await using var command = new NpgsqlCommand("SELECT pg_try_advisory_lock(hashtextextended(@contract, 82))", probe);
            command.Parameters.AddWithValue("contract", record.ContractId.ToString());
            Assert.False((bool)(await command.ExecuteScalarAsync())!); // Write still holds PostgreSQL lock.
            var closingEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            store.BeforeAcquire = () => closingEntered.TrySetResult();
            var closing = client.PostAsync($"{root}/{period.Id}/close", null);
            await closingEntered.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.False(closing.IsCompleted);
            gate.Release.TrySetResult();
            Assert.Equal(HttpStatusCode.Created, (await writing.WaitAsync(TimeSpan.FromSeconds(15))).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await closing.WaitAsync(TimeSpan.FromSeconds(15))).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(Records, record)).StatusCode);
        }
        finally { gate.Release.TrySetResult(); }
    }

    private sealed class ProductionWriteGate : SaveChangesInterceptor
    {
        public bool Enabled { get; set; }
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Enabled) { Entered.TrySetResult(); await Release.Task.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken); }
            return result;
        }
    }
}
