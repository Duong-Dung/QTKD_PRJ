using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Contracts.Persistence;
using Qtkd.Modules.Identity.Entities;
using Qtkd.Modules.Identity.Persistence;
using Qtkd.Modules.Production.DTOs;
using Qtkd.Modules.Production.Entities;
using Qtkd.Modules.Production.Periods;
using Qtkd.Modules.Production.Persistence;
using Qtkd.Modules.Production.Services;
using Qtkd.TestSupport;
using ProductionPeriodService = Qtkd.Modules.Production.Periods.ProductionPeriodService;

namespace Qtkd.UnitTests;

public class ProductionTask82Tests : IDisposable
{
    private readonly ContractsDbContext contracts = new(new DbContextOptionsBuilder<ContractsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private readonly IdentityDbContext identity = new(new DbContextOptionsBuilder<IdentityDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private readonly ProductionDbContext production = new(new DbContextOptionsBuilder<ProductionDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private readonly Task82TestStore store = new();
    private readonly Task82TestPaymentGuard payments = new();
    private readonly Contract contract = new() { EffectiveFrom = new(2026, 1, 1), EffectiveTo = new(2026, 12, 31) };
    private readonly User actor;
    private readonly Clock clock = new();
    private readonly ProductionPeriodService service;
    private static DateOnly Day(int day) => new(2026, 6, day);
    private static CreateProductionPeriodRequest Request(int from = 1, int to = 10) => new() { From = Day(from), To = Day(to) };

    public ProductionTask82Tests()
    {
        var role = new Role { Code = "STAFF", RolePermissions = [new() { Permission = new Permission { Code = "production.manage" } },
            new() { Permission = new Permission { Code = "production.unlock" } }] };
        actor = new User { Department = new Department { Code = "KT" }, UserRoles = [new() { Role = role }] };
        identity.Users.Add(actor); identity.SaveChanges(); contracts.Contracts.Add(contract); contracts.SaveChanges();
        service = NewService(store, payments);
    }

    private ProductionPeriodService NewService(IProductionPeriodStore storage, IProductionPeriodPaymentGuard paymentGuard) =>
        new(storage, paymentGuard, new(identity), contracts, production, clock);
    private async Task AddRecord(DateOnly date) { production.Records.Add(new ProductionRecord { ContractId = contract.Id, OccurredOn = date }); await production.SaveChangesAsync(); }

    [Fact]
    public async Task CreateCloseUnlock_RecordsActorUtcTimeReasonAndSnapshots()
    {
        var created = await service.CreateAsync(actor.Id, contract.Id, Request());
        Assert.Equal("Open", created.Status); Assert.Equal(actor.Id, created.CreatedBy); Assert.Equal(clock.GetUtcNow(), created.CreatedAt);
        await AddRecord(Day(1));
        var closed = await service.CloseAsync(actor.Id, contract.Id, created.Id);
        Assert.Equal("Closed", closed.Status); Assert.Equal(actor.Id, closed.ClosedBy); Assert.Equal(clock.GetUtcNow(), closed.ClosedAt);
        var opened = await service.UnlockAsync(actor.Id, contract.Id, created.Id, new() { Reason = "  Sửa số liệu khách hàng  " });
        Assert.Equal("Open", opened.Status); Assert.Null(opened.ClosedBy); Assert.Null(opened.ClosedAt);
        Assert.Equal(actor.Id, opened.UpdatedBy);
        var audit = store.Audits.ToArray();
        Assert.Equal(new[] { "Created", "Closed", "Unlocked" }, audit.Select(x => x.Action));
        Assert.All(audit, x => { Assert.Equal(actor.Id, x.ActorId); Assert.Equal(clock.GetUtcNow(), x.OccurredAt); });
        Assert.Equal("Sửa số liệu khách hàng", audit[2].Reason);
        Assert.Equal(ProductionPeriodStatus.Closed, audit[2].Before!.Status);
        Assert.Equal(ProductionPeriodStatus.Open, audit[2].After.Status);
        Assert.Single(await service.ListAsync(actor.Id, contract.Id)); Assert.Equal(0, store.ActiveLeases);
    }

    [Theory]
    [InlineData(1, 1)] [InlineData(1, 10)] [InlineData(2, 3)] [InlineData(10, 20)]
    public async Task OverlapIncludingSharedBoundary_IsRejected(int from, int to)
    {
        await service.CreateAsync(actor.Id, contract.Id, Request());
        await Assert.ThrowsAsync<ConflictException>(() => service.CreateAsync(actor.Id, contract.Id, Request(from, to)));
        Assert.Single(store.Periods); Assert.Single(store.Audits);
    }

    [Fact]
    public async Task AdjacentNonoverlappingPeriodsAndDifferentContracts_AreAllowed()
    {
        await service.CreateAsync(actor.Id, contract.Id, Request());
        await service.CreateAsync(actor.Id, contract.Id, Request(11, 20));
        var other = new Contract { EffectiveFrom = contract.EffectiveFrom, EffectiveTo = contract.EffectiveTo };
        contracts.Contracts.Add(other); await contracts.SaveChangesAsync();
        await service.CreateAsync(actor.Id, other.Id, Request());
        Assert.Equal(3, store.Periods.Count);
    }

    [Theory]
    [InlineData("reverse")] [InlineData("missing")] [InlineData("before")] [InlineData("after")]
    public async Task InvalidDates_AreRejectedBeforePersistence(string kind)
    {
        var request = Request();
        if (kind == "reverse") request.From = Day(20);
        if (kind == "missing") request.From = default;
        if (kind == "before") request.From = contract.EffectiveFrom.AddDays(-1);
        if (kind == "after") request.To = contract.EffectiveTo.AddDays(1);
        await Assert.ThrowsAsync<ValidationAppException>(() => service.CreateAsync(actor.Id, contract.Id, request));
        Assert.Empty(store.Periods); Assert.Empty(store.Audits);
    }

    [Fact]
    public async Task EmptyPeriod_ExcludesOtherDatesAndContracts_AndCannotClose()
    {
        var period = await service.CreateAsync(actor.Id, contract.Id, Request());
        await AddRecord(Day(11));
        production.Records.Add(new ProductionRecord { ContractId = Guid.NewGuid(), OccurredOn = Day(1) }); await production.SaveChangesAsync();
        await Assert.ThrowsAsync<ConflictException>(() => service.CloseAsync(actor.Id, contract.Id, period.Id));
        Assert.Equal(ProductionPeriodStatus.Open, store.Periods[period.Id].Status); Assert.Single(store.Audits);
    }

    [Fact]
    public async Task WrongStateAndContract_DoNotChangeOrAudit()
    {
        var period = await service.CreateAsync(actor.Id, contract.Id, Request());
        await Assert.ThrowsAsync<ConflictException>(() => service.UnlockAsync(actor.Id, contract.Id, period.Id, new() { Reason = "Valid reason" }));
        await AddRecord(Day(10)); await service.CloseAsync(actor.Id, contract.Id, period.Id);
        await Assert.ThrowsAsync<ConflictException>(() => service.CloseAsync(actor.Id, contract.Id, period.Id));
        await Assert.ThrowsAsync<NotFoundException>(() => service.UnlockAsync(actor.Id, Guid.NewGuid(), period.Id, new() { Reason = "Valid reason" }));
        Assert.Equal(2, store.Audits.Count);
    }

    [Theory]
    [InlineData("")] [InlineData("   ")] [InlineData(null)]
    public async Task UnlockRequiresReason(string? reason)
    {
        await Assert.ThrowsAsync<ValidationAppException>(() => service.UnlockAsync(actor.Id, contract.Id, Guid.NewGuid(), new() { Reason = reason! }));
        await Assert.ThrowsAsync<ValidationAppException>(() => service.UnlockAsync(actor.Id, contract.Id, Guid.NewGuid(), new() { Reason = new string('x', 1001) }));
        Assert.Empty(store.Audits);
    }

    [Fact]
    public async Task ActivePaymentOrUnavailablePaymentDependency_BlocksUnlock()
    {
        var period = await service.CreateAsync(actor.Id, contract.Id, Request());
        await AddRecord(Day(1)); await service.CloseAsync(actor.Id, contract.Id, period.Id);
        payments.ActiveStatements.Add((contract.Id, period.Id));
        await Assert.ThrowsAsync<ConflictException>(() => service.UnlockAsync(actor.Id, contract.Id, period.Id, new() { Reason = "Correction" }));
        payments.ActiveStatements.Clear();
        await Assert.ThrowsAsync<ConflictException>(() => NewService(store, new UnavailableProductionPeriodPaymentGuard())
            .UnlockAsync(actor.Id, contract.Id, period.Id, new() { Reason = "Correction" }));
        Assert.Equal(ProductionPeriodStatus.Closed, store.Periods[period.Id].Status); Assert.Equal(2, store.Audits.Count);
    }

    [Theory]
    [InlineData("department")] [InlineData("permission")] [InlineData("inactive")] [InlineData("departmentInactive")]
    public async Task ManageRequiresActiveOperationsDepartmentAndPermission(string kind)
    {
        if (kind == "department") actor.Department!.Code = "KD";
        if (kind == "permission") identity.RolePermissions.RemoveRange(identity.RolePermissions);
        if (kind == "inactive") actor.IsActive = false;
        if (kind == "departmentInactive") actor.Department!.IsActive = false;
        await identity.SaveChangesAsync();
        await Assert.ThrowsAsync<ForbiddenException>(() => service.CreateAsync(actor.Id, contract.Id, Request()));
        await Assert.ThrowsAsync<ForbiddenException>(() => service.CloseAsync(actor.Id, contract.Id, Guid.NewGuid()));
        await Assert.ThrowsAsync<ForbiddenException>(() => service.ListAsync(actor.Id, contract.Id));
    }

    [Fact]
    public async Task ManagePermissionAlone_DoesNotAllowUnlock()
    {
        identity.RolePermissions.RemoveRange(identity.RolePermissions.Where(x => x.Permission!.Code == "production.unlock"));
        await identity.SaveChangesAsync();
        await Assert.ThrowsAsync<ForbiddenException>(() => service.UnlockAsync(actor.Id, contract.Id, Guid.NewGuid(), new() { Reason = "Correction" }));
        Assert.Empty(store.Audits);
    }

    [Fact]
    public async Task MissingStorageDependency_IsExplicit_AndRecordGuardDoesNotOpenWrites()
    {
        var missing = new UnavailableProductionPeriodStore();
        var ex = await Assert.ThrowsAsync<ConflictException>(() => NewService(missing, payments).CreateAsync(actor.Id, contract.Id, Request()));
        Assert.Contains("PRODUCTION_PERIOD_DEPENDENCY_NOT_READY", ex.Message);
        await Assert.ThrowsAsync<ConflictException>(() => new ProductionPeriodRecordGuard(missing)
            .AcquireWritableAsync([new(contract.Id, Day(1))]));
    }

    [Theory]
    [InlineData("Created")] [InlineData("Closed")] [InlineData("Unlocked")]
    public async Task AuditFailure_DoesNotCommitTransition(string action)
    {
        ProductionPeriodDto? period = null;
        if (action != "Created") { period = await service.CreateAsync(actor.Id, contract.Id, Request()); await AddRecord(Day(1)); }
        if (action == "Unlocked") await service.CloseAsync(actor.Id, contract.Id, period!.Id);
        var before = store.Periods.Values.ToArray(); var auditCount = store.Audits.Count;
        store.FailNextAudit = true;
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            if (action == "Created") await service.CreateAsync(actor.Id, contract.Id, Request());
            if (action == "Closed") await service.CloseAsync(actor.Id, contract.Id, period!.Id);
            if (action == "Unlocked") await service.UnlockAsync(actor.Id, contract.Id, period!.Id, new() { Reason = "Correction" });
        });
        Assert.Equal(before, store.Periods.Values.ToArray()); Assert.Equal(auditCount, store.Audits.Count); Assert.Equal(0, store.ActiveLeases);
    }

    [Fact]
    public async Task RecordGuardChecksBothContractsAndInclusiveDates_AndHoldsLeaseUntilDisposed()
    {
        var period = await service.CreateAsync(actor.Id, contract.Id, Request());
        await AddRecord(Day(1)); await service.CloseAsync(actor.Id, contract.Id, period.Id);
        var guard = new ProductionPeriodRecordGuard(store);
        foreach (var day in new[] { Day(1), Day(10) })
            await Assert.ThrowsAsync<ConflictException>(() => guard.AcquireWritableAsync([new(Guid.NewGuid(), Day(11)), new(contract.Id, day)]));
        Assert.Equal(0, store.ActiveLeases);
        await using (await guard.AcquireWritableAsync([new(contract.Id, Day(11))])) Assert.Equal(1, store.ActiveLeases);
        Assert.Equal(0, store.ActiveLeases);
    }

    [Fact]
    public async Task ConcurrentOverlappingCreates_OnlyOneCommits()
    {
        async Task<bool> Attempt()
        {
            try { await service.CreateAsync(actor.Id, contract.Id, Request()); return true; }
            catch (ConflictException) { return false; }
        }
        var results = await Task.WhenAll(Attempt(), Attempt());
        Assert.Single(results, x => x); Assert.Single(store.Periods); Assert.Single(store.Audits);
    }

    private sealed class Clock : TimeProvider
    { public override DateTimeOffset GetUtcNow() => new(2026, 6, 15, 3, 0, 0, TimeSpan.Zero); }
    public void Dispose() { contracts.Dispose(); identity.Dispose(); production.Dispose(); }
}
