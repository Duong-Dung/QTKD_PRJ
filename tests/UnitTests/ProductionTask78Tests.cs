using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Contracts.Persistence;
using Qtkd.Modules.Identity.Entities;
using Qtkd.Modules.Identity.Persistence;
using Qtkd.Modules.Pricing.Entities;
using Qtkd.Modules.Pricing.Persistence;
using Qtkd.Modules.Production.DTOs;
using Qtkd.Modules.Production.Persistence;
using Qtkd.Modules.Production.Services;

namespace Qtkd.UnitTests;

public class ProductionTask78Tests : IDisposable
{
    private readonly ProductionDbContext db = new(new DbContextOptionsBuilder<ProductionDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private readonly ContractsDbContext contracts = new(new DbContextOptionsBuilder<ContractsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private readonly PricingDbContext pricing = new(new DbContextOptionsBuilder<PricingDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private readonly IdentityDbContext identity = new(new DbContextOptionsBuilder<IdentityDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private readonly Contract contract = new() { Status = ContractStatus.Active, EffectiveFrom = new(2026, 1, 1), EffectiveTo = new(2026, 12, 31) };
    private readonly User actor;
    private readonly ServiceCatalogItem catalog = new() { Code = "CONT" };
    private readonly UnitOfMeasure unit = new() { Code = "CONTAINER" };
    private readonly PeriodGuard guard = new();
    private readonly ProductionService service;

    public ProductionTask78Tests()
    {
        var role = new Role { Code = "STAFF", RolePermissions = [new() { Permission = new Permission { Code = "production.manage" } }] };
        actor = new User { Department = new Department { Code = "KT" }, UserRoles = [new() { Role = role }] };
        identity.Users.Add(actor); identity.SaveChanges();
        contracts.Contracts.Add(contract); contracts.SaveChanges();
        pricing.ServiceCatalogItems.Add(catalog); pricing.UnitsOfMeasure.Add(unit);
        pricing.PriceLists.Add(new PriceList { ContractId = contract.Id, Items = [new() { ServiceCatalogItemId = catalog.Id, UnitOfMeasureId = unit.Id }] });
        pricing.SaveChanges();
        service = NewService(guard);
    }

    private ProductionService NewService(IProductionPeriodGuard periodGuard) => new(db, contracts, pricing, identity, periodGuard, new Clock());
    private SaveProductionRecordRequest Request(decimal quantity = 1, DateOnly? date = null) => new()
    { ContractId = contract.Id, ServiceCatalogItemId = catalog.Id, UnitOfMeasureId = unit.Id, OccurredOn = date ?? new(2026, 6, 1), Quantity = quantity };

    [Fact]
    public async Task Crud_FiltersAndTotals_IncludeDateBoundaries_AndSeparateUnits()
    {
        var first = await service.SaveAsync(actor.Id, null, Request(0, contract.EffectiveFrom));
        var second = await service.SaveAsync(actor.Id, null, Request(2.1234m));
        await service.SaveAsync(actor.Id, null, Request(3, contract.EffectiveTo));
        var otherUnit = new UnitOfMeasure { Code = "TON" };
        pricing.UnitsOfMeasure.Add(otherUnit);
        pricing.PriceLists.Add(new PriceList { ContractId = contract.Id, Items = [new() { ServiceCatalogItemId = catalog.Id, UnitOfMeasureId = otherUnit.Id }] });
        await pricing.SaveChangesAsync();
        var other = Request(9); other.UnitOfMeasureId = otherUnit.Id;
        await service.SaveAsync(actor.Id, null, other);
        var updated = await service.SaveAsync(actor.Id, second.Id, Request(4));
        Assert.Equal(4, updated.Quantity);
        Assert.Equal("CONT", updated.ServiceCode);
        Assert.Equal("CONTAINER", updated.Unit);
        Assert.Equal(actor.Id, db.Records.Single(x => x.Id == second.Id).UpdatedBy);
        Assert.Equal(4, (await service.ListAsync(actor.Id, contract.Id, contract.EffectiveFrom, contract.EffectiveTo)).Count);
        Assert.Empty(await service.ListAsync(actor.Id, Guid.NewGuid(), contract.EffectiveFrom, contract.EffectiveTo));
        var totals = await service.TotalsAsync(actor.Id, contract.Id, contract.EffectiveFrom, contract.EffectiveTo);
        Assert.Equal(2, totals.Count);
        Assert.Equal(7, totals.Single(x => x.UnitOfMeasureId == unit.Id).Quantity);
        Assert.Equal(9, totals.Single(x => x.UnitOfMeasureId == otherUnit.Id).Quantity);
        Assert.Equal(2, (await service.ListAsync(actor.Id, contract.Id, new(2026, 6, 1), new(2026, 6, 1))).Count);
        await service.DeleteAsync(actor.Id, first.Id);
        await Assert.ThrowsAsync<NotFoundException>(() => service.GetAsync(actor.Id, first.Id));
        Assert.False(guard.LeaseActive);
    }

    [Theory]
    [InlineData(-1)] [InlineData(0.00001)] [InlineData(100000000000000)]
    public async Task InvalidQuantity_DoesNotWrite(decimal quantity)
    {
        await Assert.ThrowsAsync<ValidationAppException>(() => service.SaveAsync(actor.Id, null, Request(quantity)));
        Assert.Empty(db.Records);
    }

    [Theory]
    [InlineData(ContractStatus.Draft)] [InlineData(ContractStatus.Approved)]
    [InlineData(ContractStatus.Expired)] [InlineData(ContractStatus.Cancelled)]
    public async Task InactiveContract_IsRejected(ContractStatus status)
    {
        contract.Status = status; await contracts.SaveChangesAsync();
        await Assert.ThrowsAsync<ConflictException>(() => service.SaveAsync(actor.Id, null, Request()));
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task ActiveStatusOutsideCurrentValidity_IsRejected(bool future)
    {
        contract.EffectiveFrom = future ? new(2027, 1, 1) : new(2025, 1, 1);
        contract.EffectiveTo = future ? new(2027, 12, 31) : new(2025, 12, 31);
        await contracts.SaveChangesAsync();
        await Assert.ThrowsAsync<ConflictException>(() => service.SaveAsync(actor.Id, null, Request()));
    }

    [Theory]
    [InlineData(2025, 12, 31)] [InlineData(2027, 1, 1)]
    public async Task OccurrenceOutsideContract_IsRejected(int year, int month, int day) =>
        await Assert.ThrowsAsync<ValidationAppException>(() => service.SaveAsync(actor.Id, null, Request(date: new(year, month, day))));

    [Fact]
    public async Task PriceItemMustBelongToContract_AndMatchUnit()
    {
        var item = pricing.PriceItems.Single();
        item.UnitOfMeasureId = Guid.NewGuid(); await pricing.SaveChangesAsync();
        await Assert.ThrowsAsync<ValidationAppException>(() => service.SaveAsync(actor.Id, null, Request()));
        item.UnitOfMeasureId = unit.Id;
        pricing.PriceLists.Single().ContractId = Guid.NewGuid(); await pricing.SaveChangesAsync();
        await Assert.ThrowsAsync<ValidationAppException>(() => service.SaveAsync(actor.Id, null, Request()));
    }

    [Theory]
    [InlineData("department")] [InlineData("permission")] [InlineData("userInactive")] [InlineData("departmentInactive")]
    public async Task EveryOperation_RequiresActiveOperationsUserAndPermission(string reason)
    {
        if (reason == "department") actor.Department!.Code = "KD";
        if (reason == "permission") identity.RolePermissions.RemoveRange(identity.RolePermissions);
        if (reason == "userInactive") actor.IsActive = false;
        if (reason == "departmentInactive") actor.Department!.IsActive = false;
        await identity.SaveChangesAsync();
        await Assert.ThrowsAsync<ForbiddenException>(() => service.SaveAsync(actor.Id, null, Request()));
        await Assert.ThrowsAsync<ForbiddenException>(() => service.ListAsync(actor.Id, contract.Id, contract.EffectiveFrom, contract.EffectiveTo));
        await Assert.ThrowsAsync<ForbiddenException>(() => service.TotalsAsync(actor.Id, contract.Id, contract.EffectiveFrom, contract.EffectiveTo));
        await Assert.ThrowsAsync<ForbiddenException>(() => service.GetAsync(actor.Id, Guid.NewGuid()));
        await Assert.ThrowsAsync<ForbiddenException>(() => service.DeleteAsync(actor.Id, Guid.NewGuid()));
    }

    [Fact]
    public async Task ClosedPeriod_RejectsCreateUpdateDelete_AndMovingOutOrIntoPeriod()
    {
        var saved = await service.SaveAsync(actor.Id, null, Request(5));
        guard.Closed.Add(new(contract.Id, saved.OccurredOn));
        await Assert.ThrowsAsync<ConflictException>(() => service.SaveAsync(actor.Id, null, Request()));
        await Assert.ThrowsAsync<ConflictException>(() => service.SaveAsync(actor.Id, saved.Id, Request(9)));
        await Assert.ThrowsAsync<ConflictException>(() => service.SaveAsync(actor.Id, saved.Id, Request(date: saved.OccurredOn.AddDays(1))));
        await Assert.ThrowsAsync<ConflictException>(() => service.DeleteAsync(actor.Id, saved.Id));
        guard.Closed.Clear(); guard.Closed.Add(new(contract.Id, saved.OccurredOn.AddDays(1)));
        await Assert.ThrowsAsync<ConflictException>(() => service.SaveAsync(actor.Id, saved.Id, Request(date: saved.OccurredOn.AddDays(1))));
        Assert.Equal(5, (await service.GetAsync(actor.Id, saved.Id)).Quantity);
        Assert.Equal(saved.OccurredOn, db.Records.Single().OccurredOn);
    }

    [Fact]
    public async Task MissingPeriodDependency_FailsClosed_WithoutChangingData()
    {
        var saved = await service.SaveAsync(actor.Id, null, Request());
        var unavailable = NewService(new UnavailableProductionPeriodGuard());
        var error = await Assert.ThrowsAsync<ConflictException>(() => unavailable.SaveAsync(actor.Id, null, Request()));
        Assert.Contains("PRODUCTION_PERIOD_DEPENDENCY_NOT_READY", error.Message);
        await Assert.ThrowsAsync<ConflictException>(() => unavailable.SaveAsync(actor.Id, saved.Id, Request(9)));
        await Assert.ThrowsAsync<ConflictException>(() => unavailable.DeleteAsync(actor.Id, saved.Id));
        Assert.Equal(1, db.Records.Single().Quantity);
    }

    [Fact]
    public async Task MissingReferencesAndInvalidRanges_AreRejected()
    {
        var request = Request(); request.ContractId = Guid.NewGuid();
        await Assert.ThrowsAsync<NotFoundException>(() => service.SaveAsync(actor.Id, null, request));
        request = Request(); request.ServiceCatalogItemId = Guid.NewGuid();
        await Assert.ThrowsAsync<NotFoundException>(() => service.SaveAsync(actor.Id, null, request));
        request = Request(); request.UnitOfMeasureId = Guid.NewGuid();
        await Assert.ThrowsAsync<NotFoundException>(() => service.SaveAsync(actor.Id, null, request));
        await Assert.ThrowsAsync<ValidationAppException>(() => service.ListAsync(actor.Id, contract.Id, contract.EffectiveTo, contract.EffectiveFrom));
        await Assert.ThrowsAsync<ValidationAppException>(() => service.TotalsAsync(actor.Id, Guid.Empty, contract.EffectiveFrom, contract.EffectiveTo));
    }

    private sealed class Clock : TimeProvider
    { public override DateTimeOffset GetUtcNow() => new(2026, 6, 15, 0, 0, 0, TimeSpan.Zero); }
    private sealed class PeriodGuard : IProductionPeriodGuard
    {
        public HashSet<ProductionLocation> Closed { get; } = [];
        public bool LeaseActive { get; private set; }
        public Task<IAsyncDisposable> AcquireWritableAsync(IReadOnlyCollection<ProductionLocation> locations, CancellationToken ct = default)
        {
            if (locations.Any(Closed.Contains)) throw new ConflictException("Kỳ đã chốt.");
            LeaseActive = true;
            return Task.FromResult<IAsyncDisposable>(new Lease(this));
        }
        private sealed class Lease(PeriodGuard owner) : IAsyncDisposable
        { public ValueTask DisposeAsync() { owner.LeaseActive = false; return ValueTask.CompletedTask; } }
    }
    public void Dispose() { db.Dispose(); contracts.Dispose(); pricing.Dispose(); identity.Dispose(); }
}
