using System.Text;
using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Contracts.Persistence;
using Qtkd.Modules.Identity.Entities;
using Qtkd.Modules.Identity.Persistence;
using Qtkd.Modules.Pricing.Entities;
using Qtkd.Modules.Pricing.Persistence;
using Qtkd.Modules.Production.Entities;
using Qtkd.Modules.Production.Persistence;
using Qtkd.Modules.Production.Services;

namespace Qtkd.UnitTests;

[Trait("Task", "79")]
public class ProductionCsvImportTask79Tests
{
    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class AllowPeriodGuard : IProductionPeriodGuard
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

    private sealed class ClosedPeriodGuard : IProductionPeriodGuard
    {
        public Task<IAsyncDisposable> AcquireWritableAsync(
            IReadOnlyCollection<ProductionLocation> locations,
            CancellationToken ct = default)
            => throw new ConflictException("PRODUCTION_PERIOD_CLOSED: Kỳ đã chốt.");
    }

    private sealed class TestFixture : IAsyncDisposable
    {
        public ProductionDbContext ProductionDb { get; }
        public ContractsDbContext ContractsDb { get; }
        public PricingDbContext PricingDb { get; }
        public IdentityDbContext IdentityDb { get; }

        public Guid KtUserId { get; } = Guid.NewGuid();
        public Guid SalesUserId { get; } = Guid.NewGuid();
        public Guid ContractId { get; } = Guid.NewGuid();
        public Guid CustomerId { get; } = Guid.NewGuid();
        public Guid ServiceId { get; } = Guid.NewGuid();
        public Guid UnitId { get; } = Guid.NewGuid();

        public TestFixture()
        {
            var suffix = Guid.NewGuid().ToString("N");
            ProductionDb = new ProductionDbContext(new DbContextOptionsBuilder<ProductionDbContext>()
                .UseInMemoryDatabase($"ProdCsv_{suffix}").Options);
            ContractsDb = new ContractsDbContext(new DbContextOptionsBuilder<ContractsDbContext>()
                .UseInMemoryDatabase($"ContractsCsv_{suffix}").Options);
            PricingDb = new PricingDbContext(new DbContextOptionsBuilder<PricingDbContext>()
                .UseInMemoryDatabase($"PricingCsv_{suffix}").Options);
            IdentityDb = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>()
                .UseInMemoryDatabase($"IdentityCsv_{suffix}").Options);

            Seed();
        }

        private void Seed()
        {
            var deptKt = new Department { Id = Guid.NewGuid(), Code = "KT", Name = "Khai thác", IsActive = true };
            var deptKd = new Department { Id = Guid.NewGuid(), Code = "KD", Name = "Kinh doanh", IsActive = true };
            var perm = new Permission { Id = Guid.NewGuid(), Code = "production.manage", Module = "Production", Description = "Quản lý sản lượng" };
            var roleKt = new Role { Id = Guid.NewGuid(), Code = "STAFF_KT", Name = "Nhân viên Khai thác" };
            roleKt.RolePermissions.Add(new RolePermission { RoleId = roleKt.Id, PermissionId = perm.Id, Permission = perm });

            var ktUser = new User
            {
                Id = KtUserId,
                Username = "nv.khaithac",
                Email = "kt@qtkd.local",
                FullName = "Nhân viên Khai thác",
                PasswordHash = "hash",
                DepartmentId = deptKt.Id,
                Department = deptKt,
                IsActive = true
            };
            ktUser.UserRoles.Add(new UserRole { UserId = ktUser.Id, RoleId = roleKt.Id, Role = roleKt });

            var salesUser = new User
            {
                Id = SalesUserId,
                Username = "nv.kinhdoanh",
                Email = "kd@qtkd.local",
                FullName = "Nhân viên Kinh doanh",
                PasswordHash = "hash",
                DepartmentId = deptKd.Id,
                Department = deptKd,
                IsActive = true
            };

            IdentityDb.Departments.AddRange(deptKt, deptKd);
            IdentityDb.Permissions.Add(perm);
            IdentityDb.Roles.Add(roleKt);
            IdentityDb.Users.AddRange(ktUser, salesUser);
            IdentityDb.SaveChanges();

            ContractsDb.Contracts.Add(new Contract
            {
                Id = ContractId,
                Code = "HD-2026-0001",
                Title = "Hợp đồng khai thác cảng",
                CustomerId = CustomerId,
                OwnerUserId = SalesUserId,
                Status = ContractStatus.Active,
                EffectiveFrom = new DateOnly(2026, 1, 1),
                EffectiveTo = new DateOnly(2026, 12, 31)
            });
            ContractsDb.SaveChanges();

            var cat = new ServiceCategory { Id = Guid.NewGuid(), Code = "PORT", Name = "Cảng", IsActive = true };
            var unit = new UnitOfMeasure { Id = UnitId, Code = "CONTAINER", Name = "Container", Symbol = "cont", IsActive = true };
            var svc = new ServiceCatalogItem
            {
                Id = ServiceId,
                Code = "BX_CONT_20",
                Name = "Bốc xếp cont 20",
                ServiceCategoryId = cat.Id,
                UnitOfMeasureId = unit.Id,
                DefaultUnit = "Container",
                DefaultUnitPrice = 800_000m,
                IsActive = true
            };
            var pl = new PriceList
            {
                Id = Guid.NewGuid(),
                Code = "BG-2026-01",
                Name = "Bảng giá 2026",
                ContractId = ContractId,
                CustomerId = CustomerId,
                ServiceCategory = "PORT",
                ValidFrom = new DateOnly(2026, 1, 1),
                ValidTo = new DateOnly(2026, 12, 31),
                Status = PriceListStatus.Effective
            };
            pl.Items.Add(new PriceItem
            {
                Id = Guid.NewGuid(),
                PriceListId = pl.Id,
                ServiceCatalogItemId = svc.Id,
                UnitOfMeasureId = unit.Id,
                ServiceCode = svc.Code,
                ServiceName = svc.Name,
                Unit = unit.Code,
                UnitPrice = 800_000m
            });

            PricingDb.ServiceCategories.Add(cat);
            PricingDb.UnitsOfMeasure.Add(unit);
            PricingDb.ServiceCatalogItems.Add(svc);
            PricingDb.PriceLists.Add(pl);
            PricingDb.SaveChanges();
        }

        public ProductionCsvImportService CreateService(IProductionPeriodGuard? guard = null)
            => new(
                ProductionDb,
                ContractsDb,
                PricingDb,
                IdentityDb,
                guard ?? new AllowPeriodGuard(),
                new FixedTimeProvider(new DateTimeOffset(2026, 3, 15, 10, 0, 0, TimeSpan.FromHours(7))));

        public async ValueTask DisposeAsync()
        {
            await ProductionDb.DisposeAsync();
            await ContractsDb.DisposeAsync();
            await PricingDb.DisposeAsync();
            await IdentityDb.DisposeAsync();
        }
    }

    private static MemoryStream ToStream(string csv)
        => new(Encoding.UTF8.GetBytes(csv));

    [Fact]
    public async Task BuildSampleTemplateBytes_ShouldContainExpectedHeaderAndSampleRows()
    {
        await using var fx = new TestFixture();
        var svc = fx.CreateService();

        var bytes = svc.BuildSampleTemplateBytes();
        var text = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
        var lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

        Assert.True(lines.Length >= 2);
        Assert.Equal("ContractCode,ServiceCode,OccurredOn,Quantity,UnitCode,Note", lines[0]);
    }

    [Fact]
    public async Task ImportAsync_ValidCsv_ShouldImportAllRowsAtomicallyWithCsvSource()
    {
        await using var fx = new TestFixture();
        var svc = fx.CreateService();

        const string csv = """
            ContractCode,ServiceCode,OccurredOn,Quantity,UnitCode,Note
            HD-2026-0001,BX_CONT_20,2026-03-05,12.5,CONTAINER,"Bốc xếp, ca sáng"
            HD-2026-0001,BX_CONT_20,06/03/2026,8,CONTAINER,Ca chiều
            """;

        var result = await svc.ImportAsync(fx.KtUserId, ToStream(csv));

        Assert.Equal(2, result.TotalRows);
        Assert.Equal(2, result.ImportedCount);
        Assert.Equal(2, result.Records.Count);

        var saved = await fx.ProductionDb.Records.OrderBy(r => r.OccurredOn).ToListAsync();
        Assert.Equal(2, saved.Count);
        Assert.All(saved, r => Assert.Equal("CSV", r.Source));
        Assert.Equal(12.5m, saved[0].Quantity);
        Assert.Equal("Bốc xếp, ca sáng", saved[0].Note);
        Assert.Equal(new DateOnly(2026, 3, 6), saved[1].OccurredOn);
    }

    [Fact]
    public async Task ImportAsync_InvalidRows_ShouldReportLineNumbersAndInsertZeroRows()
    {
        await using var fx = new TestFixture();
        var svc = fx.CreateService();

        const string csv = """
            ContractCode,ServiceCode,OccurredOn,Quantity,UnitCode,Note
            HD-2026-0001,BX_CONT_20,2026-03-05,10,CONTAINER,Dòng 2 hợp lệ
            HD-KHONG-TON-TAI,BX_CONT_20,2026-03-06,-5,CONTAINER,Dòng 3 sai hợp đồng và số lượng âm
            HD-2026-0001,SVC_LA,31/02/2026,5,UNIT_LA,Dòng 4 sai dịch vụ ngày và đơn vị
            """;

        var ex = await Assert.ThrowsAsync<ValidationAppException>(() =>
            svc.ImportAsync(fx.KtUserId, ToStream(csv)));

        Assert.True(ex.Errors.ContainsKey("line_3"));
        Assert.True(ex.Errors.ContainsKey("line_4"));
        Assert.False(ex.Errors.ContainsKey("line_2"));
        Assert.Contains(ex.Errors["line_3"], m => m.Contains("Dòng 3", StringComparison.Ordinal));
        Assert.Contains(ex.Errors["line_4"], m => m.Contains("Dòng 4", StringComparison.Ordinal));

        // All-or-nothing: kể cả dòng 2 hợp lệ cũng KHÔNG được nhập
        Assert.Equal(0, await fx.ProductionDb.Records.CountAsync());
    }

    [Fact]
    public async Task ImportAsync_DateInClosedBillingPeriod_ShouldBlockAndInsertZeroRows()
    {
        await using var fx = new TestFixture();
        fx.ProductionDb.Periods.Add(new ProductionPeriod
        {
            Id = Guid.NewGuid(),
            ContractId = fx.ContractId,
            PeriodCode = "KY-2026-02",
            Name = "Kỳ tháng 02/2026",
            FromDate = new DateOnly(2026, 2, 1),
            ToDate = new DateOnly(2026, 2, 28),
            Status = BillingPeriodStatus.Closed,
            IsLocked = true
        });
        await fx.ProductionDb.SaveChangesAsync();

        var svc = fx.CreateService();
        const string csv = """
            ContractCode,ServiceCode,OccurredOn,Quantity,UnitCode,Note
            HD-2026-0001,BX_CONT_20,2026-03-05,10,CONTAINER,Ngày thuộc kỳ mở
            HD-2026-0001,BX_CONT_20,2026-02-15,5,CONTAINER,Ngày thuộc kỳ đã chốt
            """;

        var ex = await Assert.ThrowsAsync<ValidationAppException>(() =>
            svc.ImportAsync(fx.KtUserId, ToStream(csv)));

        Assert.True(ex.Errors.ContainsKey("line_3"));
        Assert.Contains(ex.Errors["line_3"], m => m.Contains("kỳ đã chốt", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(0, await fx.ProductionDb.Records.CountAsync());
    }

    [Fact]
    public async Task ImportAsync_WhenPeriodGuardReportsClosed_ShouldRejectAndInsertZeroRows()
    {
        await using var fx = new TestFixture();
        var svc = fx.CreateService(new ClosedPeriodGuard());

        const string csv = """
            ContractCode,ServiceCode,OccurredOn,Quantity,UnitCode,Note
            HD-2026-0001,BX_CONT_20,2026-03-05,10,CONTAINER,Test guard
            """;

        var ex = await Assert.ThrowsAsync<ConflictException>(() =>
            svc.ImportAsync(fx.KtUserId, ToStream(csv)));

        Assert.Contains("PRODUCTION_PERIOD_CLOSED", ex.Message, StringComparison.Ordinal);
        Assert.Equal(0, await fx.ProductionDb.Records.CountAsync());
    }

    [Fact]
    public async Task ImportAsync_NonKtUser_ShouldThrowForbidden()
    {
        await using var fx = new TestFixture();
        var svc = fx.CreateService();

        const string csv = """
            ContractCode,ServiceCode,OccurredOn,Quantity,UnitCode,Note
            HD-2026-0001,BX_CONT_20,2026-03-05,10,CONTAINER,Test
            """;

        await Assert.ThrowsAsync<ForbiddenException>(() =>
            svc.ImportAsync(fx.SalesUserId, ToStream(csv)));
    }
}
