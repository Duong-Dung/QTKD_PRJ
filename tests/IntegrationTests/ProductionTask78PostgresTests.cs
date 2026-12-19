using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Qtkd.Api.Persistence;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.BuildingBlocks.Persistence;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Contracts.Persistence;
using Qtkd.Modules.Identity.Persistence;
using Qtkd.Modules.Identity.Services;
using Qtkd.Modules.Pricing.Persistence;
using Qtkd.Modules.Production.DTOs;
using Qtkd.Modules.Production.Persistence;
using Qtkd.Modules.Production.Services;

namespace Qtkd.IntegrationTests;

public sealed class Task78PostgresFactAttribute : FactAttribute
{
    public Task78PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TASK78_POSTGRES_CONNECTION")))
            Skip = "Set TASK78_POSTGRES_CONNECTION to run TASK-78 against an isolated PostgreSQL database.";
    }
}

public sealed class Task78PostgresFixture : IAsyncLifetime
{
    public Task78ProductionFactory Factory { get; private set; } = null!;
    private string adminConnection = "";
    private readonly string databaseName = "qtkd_task78_test_" + Guid.NewGuid().ToString("N");

    public async Task InitializeAsync()
    {
        var supplied = Environment.GetEnvironmentVariable("TASK78_POSTGRES_CONNECTION");
        if (string.IsNullOrWhiteSpace(supplied)) return;
        var connection = new NpgsqlConnectionStringBuilder(supplied) { Database = "postgres", Pooling = false };
        adminConnection = connection.ConnectionString;
        await using var admin = new NpgsqlConnection(adminConnection);
        await admin.OpenAsync();
        await using var command = new NpgsqlCommand($"CREATE DATABASE \"{databaseName}\"", admin);
        await command.ExecuteNonQueryAsync();
        connection.Database = databaseName;
        Factory = new Task78ProductionFactory(connection.ConnectionString);
    }

    public async Task DisposeAsync()
    {
        if (Factory != null) await Factory.DisposeAsync();
        if (adminConnection.Length == 0) return;
        if (!databaseName.StartsWith("qtkd_task78_test_", StringComparison.Ordinal)) throw new InvalidOperationException();
        await using var admin = new NpgsqlConnection(adminConnection);
        await admin.OpenAsync();
        await using var command = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{databaseName}\" WITH (FORCE)", admin);
        await command.ExecuteNonQueryAsync();
    }
}

public sealed class Task78ProductionFactory(string connection) : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("Database:MigrateOnStartup", "true");
        builder.UseSetting("Database:SeedOnStartup", "true");
        builder.ConfigureTestServices(services =>
        {
            services.AddDataProtection().UseEphemeralDataProtectionProvider();
            services.AddDbContext<QtkdDbContext>(options => PostgresDbContextOptions.Configure(options, connection, "public"));
            services.AddDbContext<ProductionDbContext>(options => PostgresDbContextOptions.Configure(options, connection));
            services.AddDbContext<ContractsDbContext>(options => PostgresDbContextOptions.Configure(options, connection));
            services.AddDbContext<PricingDbContext>(options => PostgresDbContextOptions.Configure(options, connection));
            services.AddDbContext<IdentityDbContext>(options => PostgresDbContextOptions.Configure(options, connection));
        });
    }
}

[Trait("Database", "PostgreSQL")]
public class ProductionTask78PostgresTests(Task78PostgresFixture fixture) : IClassFixture<Task78PostgresFixture>
{
    private const string Root = "/api/v1/production/records";

    private static void Authenticate(WebApplicationFactory<Program> factory, HttpClient client, Guid userId)
    {
        using var scope = factory.Services.CreateScope();
        var user = scope.ServiceProvider.GetRequiredService<IdentityDbContext>().Users.Single(x => x.Id == userId);
        var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
        // No permission claims: TASK-78 checks current database rights and department.
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateAccessToken(user, [], []));
    }

    private static async Task<SaveProductionRecordRequest> PrepareAsync(WebApplicationFactory<Program> factory)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
        if (!await db.Contracts.AnyAsync())
        {
            db.Contracts.Add(new Contract { Code = "TASK78-PG", Title = "TASK-78 isolated test",
                CustomerId = await db.Customers.Select(x => x.Id).FirstAsync(),
                OwnerUserId = QtkdDataSeeder.Ids.UserNvKhaiThac,
                EffectiveFrom = new(2026, 1, 1), EffectiveTo = new(2026, 12, 31) });
            await db.SaveChangesAsync();
            await QtkdDataSeeder.SeedAsync(db);
        }
        var price = await db.PriceLists.Include(x => x.Items).FirstAsync();
        var contract = await db.Contracts.SingleAsync(x => x.Id == price.ContractId);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeBySystemTimeZoneId(DateTimeOffset.UtcNow, "Asia/Ho_Chi_Minh").DateTime);
        contract.Status = ContractStatus.Active; contract.EffectiveFrom = today.AddDays(-30); contract.EffectiveTo = today.AddDays(30);
        await db.SaveChangesAsync();
        var item = price.Items.First();
        return new SaveProductionRecordRequest { ContractId = contract.Id, ServiceCatalogItemId = item.ServiceCatalogItemId!.Value,
            UnitOfMeasureId = item.UnitOfMeasureId!.Value, OccurredOn = today, Quantity = 2.1234m };
    }

    [Task78PostgresFact]
    public async Task DefaultApi_RequiresAuthenticationAndOperationsRights_AndFailsClosedWithoutPeriodDependency()
    {
        using var client = fixture.Factory.CreateClient();
        var request = await PrepareAsync(fixture.Factory);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Root)).StatusCode);
        Authenticate(fixture.Factory, client, QtkdDataSeeder.Ids.UserAdmin);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(Root, request)).StatusCode);
        Authenticate(fixture.Factory, client, QtkdDataSeeder.Ids.UserNvKhaiThac);
        var response = await client.PostAsJsonAsync(Root, request);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("PRODUCTION_PERIOD_DEPENDENCY_NOT_READY", await response.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"{Root}?contractId={request.ContractId}&from={request.OccurredOn:yyyy-MM-dd}&to={request.OccurredOn:yyyy-MM-dd}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/swagger/v1/swagger.json")).StatusCode);
    }

    [Task78PostgresFact]
    public async Task ApiCrudAndTotals_WithTestPeriodGuard_EnforcesClosedPeriodAndDatabaseConstraints()
    {
        var guard = new TestPeriodGuard();
        await using var factory = fixture.Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<IProductionPeriodGuard>(guard)));
        using var client = factory.CreateClient();
        var request = await PrepareAsync(factory);
        Authenticate(factory, client, QtkdDataSeeder.Ids.UserNvKhaiThac);
        var response = await client.PostAsJsonAsync(Root, request);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        Assert.NotNull(response.Headers.Location);
        var saved = (await response.Content.ReadFromJsonAsync<ProductionRecordDto>())!;
        var get = await client.GetFromJsonAsync<ProductionRecordDto>($"{Root}/{saved.Id}");
        Assert.Equal(2.1234m, get!.Quantity);
        request.Quantity = 7;
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"{Root}/{saved.Id}", request)).StatusCode);
        var query = $"contractId={request.ContractId}&from={request.OccurredOn:yyyy-MM-dd}&to={request.OccurredOn:yyyy-MM-dd}";
        var totals = await client.GetFromJsonAsync<ProductionTotalDto[]>($"{Root}/totals?{query}");
        Assert.Equal(7, Assert.Single(totals!).Quantity);
        guard.Closed = true;
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync($"{Root}/{saved.Id}", request)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"{Root}/{saved.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(Root, request)).StatusCode);
        guard.Closed = false;

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
            Assert.False(db.Database.HasPendingModelChanges());
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
            await QtkdDataSeeder.SeedAsync(db); // Existing TASK-68 seed remains idempotent.
            var record = await db.ProductionRecords.SingleAsync(x => x.Id == saved.Id);
            record.Quantity = -1;
            var negative = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            Assert.Equal(PostgresErrorCodes.CheckViolation, Assert.IsType<PostgresException>(negative.InnerException).SqlState);
            db.ChangeTracker.Clear();
            record = await db.ProductionRecords.SingleAsync(x => x.Id == saved.Id);
            record.ServiceCatalogItemId = Guid.NewGuid();
            var missingService = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, Assert.IsType<PostgresException>(missingService.InnerException).SqlState);
            db.ChangeTracker.Clear();
            record = await db.ProductionRecords.SingleAsync(x => x.Id == saved.Id);
            Assert.Equal(7, record.Quantity);
        }
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"{Root}/{saved.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{Root}/{saved.Id}")).StatusCode);
    }

    // Test-only adapter. The runtime registration deliberately fails closed until TASK-81/82 exists.
    private sealed class TestPeriodGuard : IProductionPeriodGuard
    {
        public bool Closed { get; set; }
        public Task<IAsyncDisposable> AcquireWritableAsync(IReadOnlyCollection<ProductionLocation> locations, CancellationToken ct = default)
        {
            if (Closed) throw new ConflictException("Kỳ đã chốt.");
            return Task.FromResult<IAsyncDisposable>(new Lease());
        }
        private sealed class Lease : IAsyncDisposable
        { public ValueTask DisposeAsync() => ValueTask.CompletedTask; }
    }
}
