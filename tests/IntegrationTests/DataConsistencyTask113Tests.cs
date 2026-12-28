using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Qtkd.Api.Persistence;
using Qtkd.Modules.Audit.Persistence;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Payments.Entities;
using Qtkd.Modules.Payments.Persistence;
using Qtkd.Modules.Pricing.Entities;
using Qtkd.Modules.Production.Entities;
using Qtkd.Modules.Production.Persistence;

namespace Qtkd.IntegrationTests;

public sealed class Task113PostgresFactAttribute : FactAttribute
{
    public Task113PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TASK113_POSTGRES_CONNECTION")))
            Skip = "Set TASK113_POSTGRES_CONNECTION to verify TASK-113 indexes & consistency SQL against PostgreSQL.";
    }
}

public sealed class Task113PostgresFixture : IAsyncLifetime
{
    public Task78ProductionFactory Factory { get; private set; } = null!;
    private string _adminConnection = "";
    private readonly string _databaseName = "qtkd_task113_test_" + Guid.NewGuid().ToString("N");

    public async Task InitializeAsync()
    {
        var supplied = Environment.GetEnvironmentVariable("TASK113_POSTGRES_CONNECTION");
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
/// TASK-113 (PB-39): Kiểm tra nhất quán dữ liệu (4 ràng buộc) và sự tồn tại của các index tối ưu.
/// </summary>
[Trait("Task", "113")]
public sealed class DataConsistencyTask113Tests(QtkdWebApplicationFactory factory)
    : IClassFixture<QtkdWebApplicationFactory>
{
    [Fact]
    public void EfModel_ContainsAllTask113OptimizationIndexes()
    {
        using var scope = factory.Services.CreateScope();
        var qtkdDb = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
        var auditDb = scope.ServiceProvider.GetRequiredService<AuditDbContext>();
        var paymentsDb = scope.ServiceProvider.GetRequiredService<PaymentsDbContext>();

        var qtkdIndexes = qtkdDb.Model.GetEntityTypes()
            .SelectMany(e => e.GetIndexes())
            .Select(i => i.GetDatabaseName())
            .Where(n => n is not null)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.Contains("ix_workflow_step_instances_assignee_user_id_status", qtkdIndexes);
        Assert.Contains("ix_contracts_status_effective_dates", qtkdIndexes);
        Assert.Contains("ix_contracts_status_created_at", qtkdIndexes);
        Assert.Contains("ix_price_lists_contract_service_status_dates", qtkdIndexes);

        var auditIndexes = auditDb.Model.GetEntityTypes()
            .SelectMany(e => e.GetIndexes())
            .Select(i => i.GetDatabaseName())
            .Where(n => n is not null)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.Contains("ix_audit_logs_entity_type_entity_id_timestamp", auditIndexes);

        var paymentIndexes = paymentsDb.Model.GetEntityTypes()
            .SelectMany(e => e.GetIndexes())
            .Select(i => i.GetDatabaseName())
            .Where(n => n is not null)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.Contains("ix_payment_statements_active_contract_period", paymentIndexes);
        Assert.Contains("ix_payment_statements_status_created_at", paymentIndexes);
        Assert.Contains("ix_payment_statements_contract_id_created_at", paymentIndexes);
    }

    [Fact]
    public async Task ConsistencyChecks_ReturnZeroViolations_ForSeededAndValidData()
    {
        var suffix = Guid.NewGuid().ToString("N");
        await using var qtkdDb = new QtkdDbContext(
            new DbContextOptionsBuilder<QtkdDbContext>()
                .UseInMemoryDatabase($"T113QtkdClean_{suffix}")
                .Options);
        await using var productionDb = new ProductionDbContext(
            new DbContextOptionsBuilder<ProductionDbContext>()
                .UseInMemoryDatabase($"T113ProdClean_{suffix}")
                .Options);
        await using var paymentsDb = new PaymentsDbContext(
            new DbContextOptionsBuilder<PaymentsDbContext>()
                .UseInMemoryDatabase($"T113PayClean_{suffix}")
                .Options);

        var contractId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var period1 = new ProductionPeriod
        {
            ContractId = contractId,
            PeriodCode = "2026-11",
            Name = "Kỳ tháng 11",
            FromDate = new DateOnly(2026, 11, 1),
            ToDate = new DateOnly(2026, 11, 30),
            Status = BillingPeriodStatus.Closed
        };
        var period2 = new ProductionPeriod
        {
            ContractId = contractId,
            PeriodCode = "2026-12",
            Name = "Kỳ tháng 12",
            FromDate = new DateOnly(2026, 12, 1),
            ToDate = new DateOnly(2026, 12, 31),
            Status = BillingPeriodStatus.Open
        };

        qtkdDb.PriceLists.AddRange(
            new PriceList
            {
                Code = "BG-113-A",
                Name = "Bảng giá Q1-Q2",
                ContractId = contractId,
                ServiceCategory = "PORT_HANDLING",
                ValidFrom = new DateOnly(2026, 1, 1),
                ValidTo = new DateOnly(2026, 6, 30),
                Status = PriceListStatus.Effective
            },
            new PriceList
            {
                Code = "BG-113-B",
                Name = "Bảng giá Q3-Q4",
                ContractId = contractId,
                ServiceCategory = "PORT_HANDLING",
                ValidFrom = new DateOnly(2026, 7, 1),
                ValidTo = new DateOnly(2026, 12, 31),
                Status = PriceListStatus.Effective
            });
        productionDb.Periods.AddRange(period1, period2);
        paymentsDb.Statements.AddRange(
            new PaymentStatement
            {
                StatementNumber = "BTT-113-ORIG",
                ContractId = contractId,
                CustomerId = customerId,
                PeriodId = period1.Id,
                PeriodCode = period1.PeriodCode,
                PeriodName = period1.Name,
                TotalAmount = 1_000_000m,
                VatAmount = 100_000m,
                GrandTotal = 1_100_000m,
                Status = PaymentStatementStatus.Approved,
                IsAdjustment = false,
                Lines =
                [
                    new PaymentLine
                    {
                        ServiceCode = "BX_CONT_20",
                        ServiceName = "Bốc xếp 20ft",
                        Unit = "Container",
                        UnitPrice = 1_000_000m,
                        Quantity = 1m,
                        Amount = 1_000_000m,
                        VatRate = 0.10m,
                        VatAmount = 100_000m,
                        LineTotal = 1_100_000m
                    }
                ]
            },
            new PaymentStatement
            {
                StatementNumber = "BTT-113-ADJ",
                ContractId = contractId,
                CustomerId = customerId,
                PeriodId = period1.Id,
                PeriodCode = period1.PeriodCode,
                PeriodName = period1.Name,
                TotalAmount = 200_000m,
                VatAmount = 20_000m,
                GrandTotal = 220_000m,
                Status = PaymentStatementStatus.Draft,
                IsAdjustment = true
            });

        await qtkdDb.SaveChangesAsync();
        await productionDb.SaveChangesAsync();
        await paymentsDb.SaveChangesAsync();

        var violations = await EvaluateInMemoryConsistencyAsync(qtkdDb, productionDb, paymentsDb);
        Assert.Equal(0, violations.OverlappingPriceLists);
        Assert.Equal(0, violations.OverlappingPeriods);
        Assert.Equal(0, violations.NegativeUnitPriceLines);
        Assert.Equal(0, violations.DuplicateActiveOriginalStatements);
    }

    [Fact]
    public async Task ConsistencyChecks_DetectAllFourViolationTypes()
    {
        var suffix = Guid.NewGuid().ToString("N");
        await using var qtkdDb = new QtkdDbContext(
            new DbContextOptionsBuilder<QtkdDbContext>()
                .UseInMemoryDatabase($"T113QtkdDirty_{suffix}")
                .Options);
        await using var productionDb = new ProductionDbContext(
            new DbContextOptionsBuilder<ProductionDbContext>()
                .UseInMemoryDatabase($"T113ProdDirty_{suffix}")
                .Options);
        await using var paymentsDb = new PaymentsDbContext(
            new DbContextOptionsBuilder<PaymentsDbContext>()
                .UseInMemoryDatabase($"T113PayDirty_{suffix}")
                .Options);

        var contractId = Guid.NewGuid();
        var periodId = Guid.NewGuid();

        qtkdDb.PriceLists.AddRange(
            new PriceList
            {
                Code = "BG-DUP-1",
                Name = "Overlap 1",
                ContractId = contractId,
                ServiceCategory = "transport",
                ValidFrom = new DateOnly(2026, 1, 1),
                ValidTo = new DateOnly(2026, 6, 30),
                Status = PriceListStatus.Effective
            },
            new PriceList
            {
                Code = "BG-DUP-2",
                Name = "Overlap 2",
                ContractId = contractId,
                ServiceCategory = "TRANSPORT",
                ValidFrom = new DateOnly(2026, 6, 15),
                ValidTo = new DateOnly(2026, 12, 31),
                Status = PriceListStatus.Effective
            });

        productionDb.Periods.AddRange(
            new ProductionPeriod
            {
                ContractId = contractId,
                PeriodCode = "OV-1",
                Name = "Overlap Period 1",
                FromDate = new DateOnly(2026, 5, 1),
                ToDate = new DateOnly(2026, 5, 31),
                Status = BillingPeriodStatus.Open
            },
            new ProductionPeriod
            {
                ContractId = contractId,
                PeriodCode = "OV-2",
                Name = "Overlap Period 2",
                FromDate = new DateOnly(2026, 5, 25),
                ToDate = new DateOnly(2026, 6, 25),
                Status = BillingPeriodStatus.Open
            });

        paymentsDb.Statements.AddRange(
            new PaymentStatement
            {
                StatementNumber = "DUP-ORIG-1",
                ContractId = contractId,
                CustomerId = Guid.NewGuid(),
                PeriodId = periodId,
                Status = PaymentStatementStatus.Draft,
                IsAdjustment = false,
                Lines =
                [
                    new PaymentLine
                    {
                        ServiceCode = "BAD_LINE",
                        ServiceName = "Dòng đơn giá âm",
                        Unit = "Container",
                        UnitPrice = -500m,
                        Quantity = 1m
                    }
                ]
            },
            new PaymentStatement
            {
                StatementNumber = "DUP-ORIG-2",
                ContractId = contractId,
                CustomerId = Guid.NewGuid(),
                PeriodId = periodId,
                Status = PaymentStatementStatus.Submitted,
                IsAdjustment = false
            });

        await qtkdDb.SaveChangesAsync();
        await productionDb.SaveChangesAsync();
        await paymentsDb.SaveChangesAsync();

        var violations = await EvaluateInMemoryConsistencyAsync(qtkdDb, productionDb, paymentsDb);
        Assert.True(violations.OverlappingPriceLists >= 1);
        Assert.True(violations.OverlappingPeriods >= 1);
        Assert.True(violations.NegativeUnitPriceLines >= 1);
        Assert.True(violations.DuplicateActiveOriginalStatements >= 1);
    }

    private static async Task<(
        int OverlappingPriceLists,
        int OverlappingPeriods,
        int NegativeUnitPriceLines,
        int DuplicateActiveOriginalStatements)> EvaluateInMemoryConsistencyAsync(
        QtkdDbContext qtkdDb,
        ProductionDbContext productionDb,
        PaymentsDbContext paymentsDb)
    {
        var effectiveLists = await qtkdDb.PriceLists
            .AsNoTracking()
            .Where(p => p.Status == PriceListStatus.Effective)
            .ToListAsync();

        var overlappingPriceLists = effectiveLists
            .GroupBy(p => (p.ContractId, Category: p.ServiceCategory.Trim().ToLowerInvariant()))
            .Sum(g =>
            {
                var list = g.ToList();
                var count = 0;
                for (var i = 0; i < list.Count; i++)
                {
                    for (var j = i + 1; j < list.Count; j++)
                    {
                        if (list[i].ValidFrom <= list[j].ValidTo && list[j].ValidFrom <= list[i].ValidTo)
                            count++;
                    }
                }
                return count;
            });

        var periods = await productionDb.Periods.AsNoTracking().ToListAsync();
        var overlappingPeriods = periods
            .GroupBy(p => p.ContractId)
            .Sum(g =>
            {
                var list = g.ToList();
                var count = 0;
                for (var i = 0; i < list.Count; i++)
                {
                    for (var j = i + 1; j < list.Count; j++)
                    {
                        if (list[i].FromDate <= list[j].ToDate && list[j].FromDate <= list[i].ToDate)
                            count++;
                    }
                }
                return count;
            });

        var negativeLines = await paymentsDb.Lines
            .AsNoTracking()
            .CountAsync(l => l.UnitPrice < 0);

        var statements = await paymentsDb.Statements
            .AsNoTracking()
            .Where(s => !s.IsAdjustment && s.Status != PaymentStatementStatus.Cancelled)
            .ToListAsync();

        var duplicateOriginals = statements
            .GroupBy(s => (s.ContractId, s.PeriodId))
            .Count(g => g.Count() > 1);

        return (overlappingPriceLists, overlappingPeriods, negativeLines, duplicateOriginals);
    }
}

[Trait("Task", "113")]
[Trait("Database", "PostgreSQL")]
public sealed class DataConsistencyTask113PostgresTests(Task113PostgresFixture fixture)
    : IClassFixture<Task113PostgresFixture>
{
    [Task113PostgresFact]
    public async Task Postgres_MigrationsHaveNoPendingModelChanges_AndIndexesAndChecksPass()
    {
        using var scope = fixture.Factory.Services.CreateScope();
        var qtkdDb = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
        Assert.False(qtkdDb.Database.HasPendingModelChanges());
        Assert.Empty(await qtkdDb.Database.GetPendingMigrationsAsync());

        var connectionString = qtkdDb.Database.GetConnectionString()!;
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync();

        // Check new indexes exist in pg_indexes
        var expectedIndexes = new[]
        {
            "ix_contracts_status_effective_dates",
            "ix_contracts_status_created_at",
            "ix_price_lists_contract_service_status_dates",
            "ix_payment_statements_status_created_at",
            "ix_payment_statements_contract_id_created_at",
            "ix_audit_logs_entity_type_entity_id_timestamp",
            "ix_workflow_step_instances_assignee_user_id_status"
        };

        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT indexname FROM pg_indexes WHERE schemaname IN ('public', 'payments', 'audit');";
            var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                existing.Add(reader.GetString(0));
            }

            foreach (var idx in expectedIndexes)
            {
                Assert.Contains(idx, existing);
            }
        }

        // Verify all 4 consistency checks return 0 violations
        await using (var checkCmd = conn.CreateCommand())
        {
            checkCmd.CommandText = """
                SELECT (
                    SELECT COUNT(*) FROM public.price_lists p1
                    JOIN public.price_lists p2 ON p1.id < p2.id
                      AND p1.contract_id = p2.contract_id
                      AND lower(p1.service_category) = lower(p2.service_category)
                      AND p1.valid_from <= p2.valid_to AND p2.valid_from <= p1.valid_to
                    WHERE p1.status = 'Effective' AND p2.status = 'Effective'
                ) + (
                    SELECT COUNT(*) FROM production.billing_periods b1
                    JOIN production.billing_periods b2 ON b1.id < b2.id
                      AND b1.contract_id = b2.contract_id
                      AND b1.from_date <= b2.to_date AND b2.from_date <= b1.to_date
                ) + (
                    SELECT COUNT(*) FROM payments.payment_lines
                    WHERE unit_price IS NULL OR unit_price < 0
                ) + (
                    SELECT COUNT(*) FROM (
                        SELECT contract_id, period_id FROM payments.payment_statements
                        WHERE is_adjustment = FALSE AND status <> 'Cancelled'
                        GROUP BY contract_id, period_id HAVING COUNT(*) > 1
                    ) d
                );
                """;
            var totalViolations = Convert.ToInt64(await checkCmd.ExecuteScalarAsync());
            Assert.Equal(0L, totalViolations);
        }
    }
}
