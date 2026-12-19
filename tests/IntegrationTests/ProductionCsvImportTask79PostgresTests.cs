using System.Text;
using Microsoft.EntityFrameworkCore;
using Qtkd.Api.Persistence;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.BuildingBlocks.Persistence;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Contracts.Persistence;
using Qtkd.Modules.Identity.Persistence;
using Qtkd.Modules.Pricing.Entities;
using Qtkd.Modules.Pricing.Persistence;
using Qtkd.Modules.Production.Periods;
using Qtkd.Modules.Production.Persistence;
using Qtkd.Modules.Production.Services;
using Testcontainers.PostgreSql;

namespace Qtkd.IntegrationTests;

/// <summary>
/// Fixture PostgreSQL thật bằng Testcontainers cho TASK-79 (Nhập sản lượng từ CSV trong 1 DB transaction).
/// </summary>
public sealed class ProductionCsvTask79PostgresFixture : IAsyncLifetime
{
    private PostgreSqlContainer? _container;
    public string ConnectionString { get; private set; } = string.Empty;

    public async Task InitializeAsync()
    {
        _container = new PostgreSqlBuilder("postgres:16-alpine")
            .WithDatabase("qtkd_task79")
            .WithUsername("postgres")
            .WithPassword("postgres")
            .Build();

        await _container.StartAsync();
        ConnectionString = _container.GetConnectionString();

        await using var qtkdDb = CreateQtkdDbContext();
        await qtkdDb.Database.MigrateAsync();
        await QtkdDataSeeder.SeedAsync(qtkdDb);
    }

    public QtkdDbContext CreateQtkdDbContext()
    {
        var options = new DbContextOptionsBuilder<QtkdDbContext>();
        PostgresDbContextOptions.Configure(options, ConnectionString, "public");
        return new QtkdDbContext(options.Options);
    }

    public ProductionDbContext CreateProductionDbContext()
    {
        var options = new DbContextOptionsBuilder<ProductionDbContext>();
        PostgresDbContextOptions.Configure(options, ConnectionString, "production");
        return new ProductionDbContext(options.Options);
    }

    public ContractsDbContext CreateContractsDbContext()
    {
        var options = new DbContextOptionsBuilder<ContractsDbContext>();
        PostgresDbContextOptions.Configure(options, ConnectionString);
        return new ContractsDbContext(options.Options);
    }

    public PricingDbContext CreatePricingDbContext()
    {
        var options = new DbContextOptionsBuilder<PricingDbContext>();
        PostgresDbContextOptions.Configure(options, ConnectionString, "public");
        return new PricingDbContext(options.Options);
    }

    public IdentityDbContext CreateIdentityDbContext()
    {
        var options = new DbContextOptionsBuilder<IdentityDbContext>();
        PostgresDbContextOptions.Configure(options, ConnectionString);
        return new IdentityDbContext(options.Options);
    }

    public async Task DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }
}

[Trait("Task", "79")]
[Trait("Database", "PostgreSQL")]
[Trait("Category", "Testcontainers")]
public sealed class ProductionCsvImportTask79PostgresTests(ProductionCsvTask79PostgresFixture fixture)
    : IClassFixture<ProductionCsvTask79PostgresFixture>
{
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class AllowGuard : IProductionPeriodGuard
    {
        public Task<IAsyncDisposable> AcquireWritableAsync(
            IReadOnlyCollection<ProductionLocation> locations,
            CancellationToken ct = default)
            => Task.FromResult<IAsyncDisposable>(new NoopDisposable());

        private sealed class NoopDisposable : IAsyncDisposable
        {
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class ClosedFebPeriodStore(Guid contractId) : IProductionPeriodStore
    {
        public Task<IProductionPeriodSession> AcquireAsync(
            IReadOnlyCollection<Guid> contractIds,
            CancellationToken ct = default)
            => Task.FromResult<IProductionPeriodSession>(new Session(contractId));

        private sealed class Session(Guid targetContractId) : IProductionPeriodSession
        {
            public Task<IReadOnlyList<ProductionPeriodSnapshot>> ListAsync(Guid contractId, CancellationToken ct = default)
            {
                if (contractId != targetContractId)
                {
                    return Task.FromResult<IReadOnlyList<ProductionPeriodSnapshot>>([]);
                }

                IReadOnlyList<ProductionPeriodSnapshot> periods =
                [
                    new ProductionPeriodSnapshot(
                        Guid.NewGuid(),
                        contractId,
                        new DateOnly(2026, 2, 1),
                        new DateOnly(2026, 2, 28),
                        ProductionPeriodStatus.Closed,
                        QtkdDataSeeder.Ids.UserNvKhaiThac,
                        DateTimeOffset.UtcNow)
                ];
                return Task.FromResult(periods);
            }

            public Task SaveAsync(ProductionPeriodSnapshot period, ProductionPeriodAudit audit, CancellationToken ct = default)
                => Task.CompletedTask;

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private async Task<(Contract Contract, string ServiceCode, string UnitCode)> SeedContractWithPriceListAsync(string prefix)
    {
        await using var db = fixture.CreateQtkdDbContext();
        var service = await db.ServiceCatalogItems
            .AsNoTracking()
            .Include(s => s.ServiceCategory)
            .Include(s => s.UnitOfMeasure)
            .FirstAsync(s => s.IsActive);

        var contract = new Contract
        {
            Id = Guid.CreateVersion7(),
            Code = $"{prefix}-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}",
            Title = $"Hợp đồng CSV {prefix}",
            CustomerId = QtkdDataSeeder.Ids.CustomerBienDong,
            OwnerUserId = QtkdDataSeeder.Ids.UserNvKinhDoanh,
            Status = ContractStatus.Active,
            EffectiveFrom = new DateOnly(2026, 1, 1),
            EffectiveTo = new DateOnly(2026, 12, 31),
            ContractValue = 120_000_000m
        };

        var priceList = new PriceList
        {
            Id = Guid.CreateVersion7(),
            Code = $"BG-{prefix}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}",
            Name = $"Bảng giá {prefix}",
            ContractId = contract.Id,
            CustomerId = contract.CustomerId,
            ServiceCategoryId = service.ServiceCategoryId,
            ServiceCategory = service.ServiceCategory?.Code ?? "PORT_HANDLING",
            ValidFrom = new DateOnly(2026, 1, 1),
            ValidTo = new DateOnly(2026, 12, 31),
            Status = PriceListStatus.Effective
        };
        priceList.Items.Add(new PriceItem
        {
            Id = Guid.CreateVersion7(),
            PriceListId = priceList.Id,
            ServiceCatalogItemId = service.Id,
            UnitOfMeasureId = service.UnitOfMeasureId,
            ServiceCode = service.Code,
            ServiceName = service.Name,
            Unit = service.UnitOfMeasure?.Code ?? service.DefaultUnit,
            UnitPrice = 500_000m
        });

        db.Contracts.Add(contract);
        db.PriceLists.Add(priceList);
        await db.SaveChangesAsync();

        return (contract, service.Code, service.UnitOfMeasure?.Code ?? service.DefaultUnit);
    }

    private ProductionCsvImportService CreateService(
        ProductionDbContext prodDb,
        ContractsDbContext contractsDb,
        PricingDbContext pricingDb,
        IdentityDbContext identityDb,
        IProductionPeriodGuard? guard = null)
        => new(
            prodDb,
            contractsDb,
            pricingDb,
            identityDb,
            guard ?? new AllowGuard(),
            new FixedClock(new DateTimeOffset(2026, 3, 15, 9, 0, 0, TimeSpan.FromHours(7))));

    [Fact]
    public async Task PostgresImportCsv_ValidRows_ShouldCommitAtomicallyInSingleTransaction()
    {
        var (contract, serviceCode, unitCode) = await SeedContractWithPriceListAsync("T79-OK");

        await using var prodDb = fixture.CreateProductionDbContext();
        await using var contractsDb = fixture.CreateContractsDbContext();
        await using var pricingDb = fixture.CreatePricingDbContext();
        await using var identityDb = fixture.CreateIdentityDbContext();

        var svc = CreateService(prodDb, contractsDb, pricingDb, identityDb);
        var csv = $"""
            ContractCode,ServiceCode,OccurredOn,Quantity,UnitCode,Note
            {contract.Code},{serviceCode},2026-03-05,15.25,{unitCode},Chuyến sáng
            {contract.Code},{serviceCode},06/03/2026,10,{unitCode},Chuyến chiều
            """;

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));
        var result = await svc.ImportAsync(QtkdDataSeeder.Ids.UserNvKhaiThac, stream);

        Assert.Equal(2, result.ImportedCount);

        await using var verifyDb = fixture.CreateProductionDbContext();
        var rows = await verifyDb.Records
            .AsNoTracking()
            .Where(r => r.ContractId == contract.Id)
            .OrderBy(r => r.OccurredOn)
            .ToListAsync();

        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Equal("CSV", r.Source));
        Assert.Equal(15.25m, rows[0].Quantity);
        Assert.Equal(10m, rows[1].Quantity);
    }

    [Fact]
    public async Task PostgresImportCsv_InvalidRow_ShouldReportLineNumbersAndInsertZeroRows()
    {
        var (contract, serviceCode, unitCode) = await SeedContractWithPriceListAsync("T79-ERR");

        await using var prodDb = fixture.CreateProductionDbContext();
        await using var contractsDb = fixture.CreateContractsDbContext();
        await using var pricingDb = fixture.CreatePricingDbContext();
        await using var identityDb = fixture.CreateIdentityDbContext();

        var svc = CreateService(prodDb, contractsDb, pricingDb, identityDb);
        var csv = $"""
            ContractCode,ServiceCode,OccurredOn,Quantity,UnitCode,Note
            {contract.Code},{serviceCode},2026-03-05,12,{unitCode},Dòng 2 hợp lệ
            {contract.Code},{serviceCode},2026-03-07,-1,{unitCode},Dòng 3 số lượng âm
            HD-KHONG-TON-TAI,{serviceCode},2026-03-08,5,{unitCode},Dòng 4 sai mã hợp đồng
            """;

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));
        var ex = await Assert.ThrowsAsync<ValidationAppException>(() =>
            svc.ImportAsync(QtkdDataSeeder.Ids.UserNvKhaiThac, stream));

        Assert.True(ex.Errors.ContainsKey("line_3"));
        Assert.True(ex.Errors.ContainsKey("line_4"));
        Assert.False(ex.Errors.ContainsKey("line_2"));

        await using var verifyDb = fixture.CreateProductionDbContext();
        var count = await verifyDb.Records.CountAsync(r => r.ContractId == contract.Id);
        Assert.Equal(0, count);
    }

    [Fact]
    public async Task PostgresImportCsv_DateInClosedPeriod_ShouldBlockAndInsertZeroRows()
    {
        var (contract, serviceCode, unitCode) = await SeedContractWithPriceListAsync("T79-LOCK");

        await using var prodDb = fixture.CreateProductionDbContext();
        await using var contractsDb = fixture.CreateContractsDbContext();
        await using var pricingDb = fixture.CreatePricingDbContext();
        await using var identityDb = fixture.CreateIdentityDbContext();

        var guard = new ProductionPeriodRecordGuard(new ClosedFebPeriodStore(contract.Id));
        var svc = CreateService(prodDb, contractsDb, pricingDb, identityDb, guard);
        var csv = $"""
            ContractCode,ServiceCode,OccurredOn,Quantity,UnitCode,Note
            {contract.Code},{serviceCode},2026-03-05,12,{unitCode},Ngày kỳ mở
            {contract.Code},{serviceCode},2026-02-14,4,{unitCode},Ngày kỳ đã chốt
            """;

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));
        var ex = await Assert.ThrowsAsync<ConflictException>(() =>
            svc.ImportAsync(QtkdDataSeeder.Ids.UserNvKhaiThac, stream));

        Assert.Contains("PRODUCTION_PERIOD_CLOSED", ex.Message, StringComparison.Ordinal);

        await using var verifyDb = fixture.CreateProductionDbContext();
        var count = await verifyDb.Records.CountAsync(r => r.ContractId == contract.Id);
        Assert.Equal(0, count);
    }
}
