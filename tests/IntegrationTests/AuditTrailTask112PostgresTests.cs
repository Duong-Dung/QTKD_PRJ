using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Qtkd.Api.Persistence;
using Qtkd.Modules.Audit.Persistence;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Contracts.Persistence;
using Qtkd.Modules.Payments.Entities;
using Qtkd.Modules.Payments.Persistence;
using Qtkd.Modules.Pricing.Entities;
using Qtkd.Modules.Pricing.Persistence;

namespace Qtkd.IntegrationTests;

public sealed class Task112PostgresFactAttribute : FactAttribute
{
    public Task112PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TASK112_POSTGRES_CONNECTION")))
            Skip = "Set TASK112_POSTGRES_CONNECTION to run real PostgreSQL Audit Trail & trigger immutability tests.";
    }
}

public sealed class Task112PostgresFixture : IAsyncLifetime
{
    public Task78ProductionFactory Factory { get; private set; } = null!;
    private string _adminConnection = "";
    private readonly string _databaseName = "qtkd_task112_test_" + Guid.NewGuid().ToString("N");

    public async Task InitializeAsync()
    {
        var supplied = Environment.GetEnvironmentVariable("TASK112_POSTGRES_CONNECTION");
        if (string.IsNullOrWhiteSpace(supplied)) return;

        var builder = new NpgsqlConnectionStringBuilder(supplied) { Database = "postgres", Pooling = false };
        _adminConnection = builder.ConnectionString;
        await using var admin = new NpgsqlConnection(_adminConnection);
        await admin.OpenAsync();
        await using var createCmd = new NpgsqlCommand($"CREATE DATABASE \"{_databaseName}\"", admin);
        await createCmd.ExecuteNonQueryAsync();

        builder.Database = _databaseName;
        Factory = new Task78ProductionFactory(builder.ConnectionString);
    }

    public async Task DisposeAsync()
    {
        if (Factory != null) await Factory.DisposeAsync();
        if (_adminConnection.Length == 0) return;
        await using var admin = new NpgsqlConnection(_adminConnection);
        await admin.OpenAsync();
        await using var dropCmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{_databaseName}\" WITH (FORCE)", admin);
        await dropCmd.ExecuteNonQueryAsync();
    }
}

/// <summary>
/// TASK-112 (PB-32): Integration tests trên PostgreSQL thật cho interceptor + trigger bất biến trg_audit_logs_immutable.
/// </summary>
[Trait("Task", "112")]
[Trait("Database", "PostgreSQL")]
public sealed class AuditTrailTask112PostgresTests(Task112PostgresFixture fixture)
    : IClassFixture<Task112PostgresFixture>
{
    [Task112PostgresFact]
    public async Task Postgres_InterceptorWritesImmutableSnapshots_AndTriggerBlocksUpdateAndDelete()
    {
        using var scope = fixture.Factory.Services.CreateScope();
        var qtkdDb = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
        var contractsDb = scope.ServiceProvider.GetRequiredService<ContractsDbContext>();
        var pricingDb = scope.ServiceProvider.GetRequiredService<PricingDbContext>();
        var paymentsDb = scope.ServiceProvider.GetRequiredService<PaymentsDbContext>();
        var auditDb = scope.ServiceProvider.GetRequiredService<AuditDbContext>();

        var customerId = await qtkdDb.Customers.Select(c => c.Id).FirstAsync();

        // 1. Contract Create -> Update -> Approve
        var contract = new Contract
        {
            Code = "T112-" + Guid.NewGuid().ToString("N")[..12],
            CustomerId = customerId,
            Title = "Hợp đồng gốc",
            EffectiveFrom = new DateOnly(2026, 1, 1),
            EffectiveTo = new DateOnly(2026, 12, 31),
            ContractValue = 100_000_000m,
            OwnerUserId = QtkdDataSeeder.Ids.UserNvKinhDoanh,
            Status = ContractStatus.Draft
        };
        contractsDb.Contracts.Add(contract);
        await contractsDb.SaveChangesAsync();

        contract.Title = "Hợp đồng sửa lần 1";
        contract.ContractValue = 200_000_000m;
        await contractsDb.SaveChangesAsync();

        contract.Status = ContractStatus.Approved;
        await contractsDb.SaveChangesAsync();

        // 2. PriceList Create
        var priceList = new PriceList
        {
            Code = "BG-T112-" + Guid.NewGuid().ToString("N")[..8],
            Name = "Bảng giá test",
            ContractId = contract.Id,
            ServiceCategory = "PORT_HANDLING",
            ValidFrom = new DateOnly(2026, 1, 1),
            ValidTo = new DateOnly(2026, 12, 31),
            Status = PriceListStatus.Draft
        };
        pricingDb.PriceLists.Add(priceList);
        await pricingDb.SaveChangesAsync();

        // 3. PaymentStatement Create
        var statement = new PaymentStatement
        {
            StatementNumber = "BTT-T112-" + Guid.NewGuid().ToString("N")[..8],
            ContractId = contract.Id,
            CustomerId = customerId,
            PeriodId = Guid.NewGuid(),
            PeriodCode = "2026-12",
            PeriodName = "Kỳ tháng 12",
            TotalAmount = 10_000_000m,
            VatAmount = 1_000_000m,
            GrandTotal = 11_000_000m,
            Status = PaymentStatementStatus.Draft
        };
        paymentsDb.Statements.Add(statement);
        await paymentsDb.SaveChangesAsync();

        // Assert snapshots exist & old values are preserved
        var contractAudits = await auditDb.AuditLogs
            .AsNoTracking()
            .Where(a => a.EntityType == "Contract" && a.EntityId == contract.Id.ToString())
            .OrderBy(a => a.Timestamp)
            .ToListAsync();
        Assert.Equal(["Create", "Update", "Approve"], contractAudits.Select(a => a.Action));
        Assert.Equal("Hợp đồng gốc", JsonDocument.Parse(contractAudits[0].AfterJson!).RootElement.GetProperty("Title").GetString());
        Assert.Equal("Hợp đồng gốc", JsonDocument.Parse(contractAudits[1].BeforeJson!).RootElement.GetProperty("Title").GetString());
        Assert.Equal("Hợp đồng sửa lần 1", JsonDocument.Parse(contractAudits[1].AfterJson!).RootElement.GetProperty("Title").GetString());
        Assert.Equal("Approved", JsonDocument.Parse(contractAudits[2].AfterJson!).RootElement.GetProperty("Status").GetString());

        Assert.True(await auditDb.AuditLogs.AnyAsync(a => a.EntityType == "PriceList" && a.EntityId == priceList.Id.ToString() && a.Action == "Create"));
        Assert.True(await auditDb.AuditLogs.AnyAsync(a => a.EntityType == "PaymentStatement" && a.EntityId == statement.Id.ToString() && a.Action == "Create"));

        // 4. Raw SQL UPDATE & DELETE must be blocked by trg_audit_logs_immutable
        var targetAuditId = contractAudits[0].Id;
        var updateEx = await Assert.ThrowsAsync<PostgresException>(() =>
            auditDb.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE audit.audit_logs SET note = 'tampered' WHERE id = {targetAuditId}"));
        Assert.Contains("immutable", updateEx.MessageText, StringComparison.OrdinalIgnoreCase);

        var deleteEx = await Assert.ThrowsAsync<PostgresException>(() =>
            auditDb.Database.ExecuteSqlInterpolatedAsync(
                $"DELETE FROM audit.audit_logs WHERE id = {targetAuditId}"));
        Assert.Contains("immutable", deleteEx.MessageText, StringComparison.OrdinalIgnoreCase);
    }
}
