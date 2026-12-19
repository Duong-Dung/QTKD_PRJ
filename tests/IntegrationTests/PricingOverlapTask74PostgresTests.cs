using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Qtkd.Api.Persistence;
using Qtkd.BuildingBlocks.Contracts;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.BuildingBlocks.Persistence;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Pricing.DTOs;
using Qtkd.Modules.Pricing.Entities;
using Qtkd.Modules.Pricing.Persistence;
using Qtkd.Modules.Pricing.Services;
using Testcontainers.PostgreSql;

namespace Qtkd.IntegrationTests;

/// <summary>
/// Fixture PostgreSQL thật bằng Testcontainers cho TASK-74:
/// áp dụng toàn bộ migration EF Core (gồm extension btree_gist và constraint EXCLUDE ex_price_lists_effective_no_overlap).
/// </summary>
public sealed class PricingTask74PostgresFixture : IAsyncLifetime
{
    private PostgreSqlContainer? _container;
    public string ConnectionString { get; private set; } = string.Empty;

    public async Task InitializeAsync()
    {
        _container = new PostgreSqlBuilder("postgres:16-alpine")
            .WithDatabase("qtkd_task74")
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

    public PricingDbContext CreatePricingDbContext()
    {
        var options = new DbContextOptionsBuilder<PricingDbContext>();
        PostgresDbContextOptions.Configure(options, ConnectionString, "public");
        return new PricingDbContext(options.Options);
    }

    public async Task DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }
}

[Trait("Task", "74")]
[Trait("Database", "PostgreSQL")]
[Trait("Category", "Testcontainers")]
public sealed class PricingOverlapTask74PostgresTests(PricingTask74PostgresFixture fixture)
    : IClassFixture<PricingTask74PostgresFixture>
{
    private sealed class RealContractLookup(QtkdDbContext db) : IContractLookupService
    {
        public async Task<ContractLookupDto?> GetByIdAsync(Guid contractId, CancellationToken ct = default)
        {
            var c = await db.Contracts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == contractId, ct);
            if (c is null) return null;

            return new ContractLookupDto(
                c.Id,
                c.Code,
                c.CustomerId,
                c.Title,
                c.EffectiveFrom,
                c.EffectiveTo,
                c.Status.ToString(),
                c.Status is ContractStatus.Approved or ContractStatus.Active,
                c.OwnerUserId);
        }
    }

    private async Task<Contract> SeedApprovedContractAsync(string prefix)
    {
        await using var db = fixture.CreateQtkdDbContext();
        var contract = new Contract
        {
            Id = Guid.CreateVersion7(),
            Code = $"{prefix}-{Guid.NewGuid().ToString("N")[..10].ToUpperInvariant()}",
            Title = $"Hợp đồng kiểm thử TASK-74 ({prefix})",
            CustomerId = QtkdDataSeeder.Ids.CustomerBienDong,
            OwnerUserId = QtkdDataSeeder.Ids.UserNvKinhDoanh,
            Status = ContractStatus.Active,
            EffectiveFrom = new DateOnly(2026, 1, 1),
            EffectiveTo = new DateOnly(2026, 12, 31),
            ContractValue = 100_000_000m
        };
        db.Contracts.Add(contract);
        await db.SaveChangesAsync();
        return contract;
    }

    [Fact]
    public async Task PostgresExcludeConstraint_ShouldRejectOverlappingAndSameDayEffectivePriceLists()
    {
        var contract = await SeedApprovedContractAsync("T74-EXCL");

        await using var db = fixture.CreatePricingDbContext();
        var pl1 = new PriceList
        {
            Id = Guid.CreateVersion7(),
            Code = $"BG-DB1-{Guid.NewGuid().ToString("N")[..8]}",
            Name = "Bảng giá Effective gốc",
            ContractId = contract.Id,
            CustomerId = contract.CustomerId,
            ServiceCategory = "PORT_HANDLING",
            ValidFrom = new DateOnly(2026, 1, 1),
            ValidTo = new DateOnly(2026, 1, 31),
            Version = 1,
            Status = PriceListStatus.Effective
        };
        db.PriceLists.Add(pl1);
        await db.SaveChangesAsync();

        // Ca 1: Chạm đúng ngày biên 31/01/2026 (khác chữ hoa/thường service_category vẫn bị chặn bởi lower(service_category))
        await using (var dbTouch = fixture.CreatePricingDbContext())
        {
            dbTouch.PriceLists.Add(new PriceList
            {
                Id = Guid.CreateVersion7(),
                Code = $"BG-DB2-{Guid.NewGuid().ToString("N")[..8]}",
                Name = "Bảng giá chạm đúng 1 ngày cuối",
                ContractId = contract.Id,
                CustomerId = contract.CustomerId,
                ServiceCategory = "port_handling",
                ValidFrom = new DateOnly(2026, 1, 31),
                ValidTo = new DateOnly(2026, 2, 28),
                Version = 1,
                Status = PriceListStatus.Effective
            });

            var ex = await Assert.ThrowsAsync<DbUpdateException>(() => dbTouch.SaveChangesAsync());
            var pgEx = Assert.IsType<PostgresException>(ex.InnerException);
            Assert.Equal(PostgresErrorCodes.ExclusionViolation, pgEx.SqlState);
            Assert.Equal("ex_price_lists_effective_no_overlap", pgEx.ConstraintName);
        }

        // Ca 2: Cùng một ngày đơn lẻ nằm trong khoảng hiệu lực (15/01/2026..15/01/2026)
        await using (var dbSameDay = fixture.CreatePricingDbContext())
        {
            dbSameDay.PriceLists.Add(new PriceList
            {
                Id = Guid.CreateVersion7(),
                Code = $"BG-DB3-{Guid.NewGuid().ToString("N")[..8]}",
                Name = "Bảng giá trùng đúng 1 ngày",
                ContractId = contract.Id,
                CustomerId = contract.CustomerId,
                ServiceCategory = "PORT_HANDLING",
                ValidFrom = new DateOnly(2026, 1, 15),
                ValidTo = new DateOnly(2026, 1, 15),
                Version = 1,
                Status = PriceListStatus.Effective
            });

            var ex = await Assert.ThrowsAsync<DbUpdateException>(() => dbSameDay.SaveChangesAsync());
            var pgEx = Assert.IsType<PostgresException>(ex.InnerException);
            Assert.Equal(PostgresErrorCodes.ExclusionViolation, pgEx.SqlState);
            Assert.Equal("ex_price_lists_effective_no_overlap", pgEx.ConstraintName);
        }
    }

    [Fact]
    public async Task PostgresExcludeConstraint_ShouldAllowAdjacentDates_DifferentCategory_AndDifferentContract()
    {
        var contractA = await SeedApprovedContractAsync("T74-OK-A");
        var contractB = await SeedApprovedContractAsync("T74-OK-B");

        await using var db = fixture.CreatePricingDbContext();
        var suffix = Guid.NewGuid().ToString("N")[..6];

        // 1. Gốc: HĐ A, PORT_HANDLING, 01/01..31/01
        db.PriceLists.Add(new PriceList
        {
            Id = Guid.CreateVersion7(),
            Code = $"BG-OK1-{suffix}",
            Name = "Gốc tháng 1",
            ContractId = contractA.Id,
            CustomerId = contractA.CustomerId,
            ServiceCategory = "PORT_HANDLING",
            ValidFrom = new DateOnly(2026, 1, 1),
            ValidTo = new DateOnly(2026, 1, 31),
            Version = 1,
            Status = PriceListStatus.Effective
        });

        // 2. Liền kề ngày: HĐ A, PORT_HANDLING, 01/02..28/02 -> HỢP LỆ
        db.PriceLists.Add(new PriceList
        {
            Id = Guid.CreateVersion7(),
            Code = $"BG-OK2-{suffix}",
            Name = "Liền kề tháng 2",
            ContractId = contractA.Id,
            CustomerId = contractA.CustomerId,
            ServiceCategory = "PORT_HANDLING",
            ValidFrom = new DateOnly(2026, 2, 1),
            ValidTo = new DateOnly(2026, 2, 28),
            Version = 1,
            Status = PriceListStatus.Effective
        });

        // 3. Khác loại dịch vụ: HĐ A, WAREHOUSING, 01/01..31/01 -> HỢP LỆ
        db.PriceLists.Add(new PriceList
        {
            Id = Guid.CreateVersion7(),
            Code = $"BG-OK3-{suffix}",
            Name = "Khác loại dịch vụ",
            ContractId = contractA.Id,
            CustomerId = contractA.CustomerId,
            ServiceCategory = "WAREHOUSING",
            ValidFrom = new DateOnly(2026, 1, 1),
            ValidTo = new DateOnly(2026, 1, 31),
            Version = 1,
            Status = PriceListStatus.Effective
        });

        // 4. Khác hợp đồng: HĐ B, PORT_HANDLING, 01/01..31/01 -> HỢP LỆ
        db.PriceLists.Add(new PriceList
        {
            Id = Guid.CreateVersion7(),
            Code = $"BG-OK4-{suffix}",
            Name = "Khác hợp đồng",
            ContractId = contractB.Id,
            CustomerId = contractB.CustomerId,
            ServiceCategory = "PORT_HANDLING",
            ValidFrom = new DateOnly(2026, 1, 1),
            ValidTo = new DateOnly(2026, 1, 31),
            Version = 1,
            Status = PriceListStatus.Effective
        });

        var saved = await db.SaveChangesAsync();
        Assert.Equal(4, saved);
    }

    [Fact]
    public async Task PostgresEndToEnd_UsedPriceListBlocksEdit_AndNewVersionSupersedesOldWithoutConstraintViolation()
    {
        var contract = await SeedApprovedContractAsync("T74-VER");

        await using var qtkdDb = fixture.CreateQtkdDbContext();
        await using var pricingDb = fixture.CreatePricingDbContext();
        var serviceItem = await pricingDb.ServiceCatalogItems
            .AsNoTracking()
            .Include(s => s.ServiceCategory)
            .Include(s => s.UnitOfMeasure)
            .FirstAsync(s => s.IsActive);
        var categoryCode = serviceItem.ServiceCategory?.Code ?? "PORT_HANDLING";
        var unitCode = serviceItem.UnitOfMeasure?.Code ?? serviceItem.DefaultUnit;

        var svc = new PricingService(pricingDb, new RealContractLookup(qtkdDb));
        var transition = new PriceListStatusTransitionHandler(pricingDb, NullLogger<PriceListStatusTransitionHandler>.Instance);

        // Tạo v1 -> duyệt -> kích hoạt Effective trên PostgreSQL thật
        var v1 = await svc.CreateAsync(new CreatePriceListRequest(
            contract.Id,
            $"BG-E2E-{Guid.NewGuid().ToString("N")[..8]}",
            "Bảng giá E2E v1",
            categoryCode,
            new DateOnly(2026, 1, 1),
            new DateOnly(2026, 12, 31),
            [new PriceItemRequest(serviceItem.Code, unitCode, 500_000m)]));

        await svc.ApproveAsync(v1.Id);
        await transition.ExecuteAsync(new DateOnly(2026, 2, 1));

        // Đánh dấu đã dùng -> chặn sửa (PRC-05)
        await svc.MarkContractPriceListsUsedAsync(contract.Id, new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 28));

        var editEx = await Assert.ThrowsAsync<ConflictException>(() => svc.UpdateAsync(
            v1.Id,
            new UpdatePriceListRequest(
                "Sửa v1 đã dùng",
                categoryCode,
                new DateOnly(2026, 1, 1),
                new DateOnly(2026, 12, 31),
                [new PriceItemRequest(serviceItem.Code, unitCode, 550_000m)])));
        Assert.Contains("hãy tạo phiên bản mới", editEx.Message, StringComparison.OrdinalIgnoreCase);

        // Tạo v2 cùng khoảng ngày hiệu lực -> duyệt -> kích hoạt trong PostgreSQL thật (v1 -> Superseded, v2 -> Effective)
        var v2 = await svc.CreateNewVersionAsync(v1.Id, new CreatePriceListVersionRequest(
            "Bảng giá E2E v2",
            new DateOnly(2026, 1, 1),
            new DateOnly(2026, 12, 31),
            [new PriceItemRequest(serviceItem.Code, unitCode, 560_000m)],
            "Cập nhật giá v2"));

        await svc.ApproveAsync(v2.Id);
        await transition.ExecuteAsync(new DateOnly(2026, 3, 1));

        await using var verifyDb = fixture.CreatePricingDbContext();
        var v1Row = await verifyDb.PriceLists.AsNoTracking().SingleAsync(p => p.Id == v1.Id);
        var v2Row = await verifyDb.PriceLists.AsNoTracking().SingleAsync(p => p.Id == v2.Id);

        Assert.Equal(PriceListStatus.Superseded, v1Row.Status);
        Assert.True(v1Row.IsUsed);
        Assert.Equal(PriceListStatus.Effective, v2Row.Status);
        Assert.Equal(2, v2Row.Version);
        Assert.Equal(v1.Id, v2Row.PreviousVersionId);
    }
}
