using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Qtkd.BuildingBlocks.Scheduling;
using Qtkd.Modules.Pricing.Entities;
using Qtkd.Modules.Pricing.Persistence;
using Qtkd.Modules.Pricing.Services;

namespace Qtkd.UnitTests;

public class DailyStatusTransitionUnitTests
{
    private static PricingDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<PricingDbContext>()
            .UseInMemoryDatabase($"DailyJobTests_{Guid.NewGuid()}")
            .Options;
        return new PricingDbContext(options);
    }

    [Fact]
    public async Task ExecuteAsync_ShouldActivateApprovedOnValidFrom_SupersedeOldVersion_AndExpirePastValidTo()
    {
        await using var db = CreateDbContext();
        var contractId = Guid.NewGuid();
        var v1Id = Guid.NewGuid();

        var oldEffective = new PriceList
        {
            Id = v1Id,
            Code = "BG-01",
            Name = "Bảng giá v1",
            Scope = PriceListScope.Contract,
            ContractId = contractId,
            ServiceCategory = "PORT_HANDLING",
            ValidFrom = new DateOnly(2026, 1, 1),
            ValidTo = new DateOnly(2026, 12, 31),
            Version = 1,
            Status = PriceListStatus.Effective
        };

        var newApprovedSameChain = new PriceList
        {
            Id = Guid.NewGuid(),
            Code = "BG-01",
            Name = "Bảng giá v2",
            Scope = PriceListScope.Contract,
            ContractId = contractId,
            ServiceCategory = "PORT_HANDLING",
            ValidFrom = new DateOnly(2026, 6, 1),
            ValidTo = new DateOnly(2026, 12, 31),
            Version = 2,
            PreviousVersionId = v1Id,
            Status = PriceListStatus.Approved
        };

        var expiringEffective = new PriceList
        {
            Id = Guid.NewGuid(),
            Code = "BG-02",
            Name = "Bảng giá hết hạn",
            Scope = PriceListScope.Contract,
            ContractId = contractId,
            ServiceCategory = "WAREHOUSE",
            ValidFrom = new DateOnly(2026, 1, 1),
            ValidTo = new DateOnly(2026, 5, 31),
            Version = 1,
            Status = PriceListStatus.Effective
        };

        db.PriceLists.AddRange(oldEffective, newApprovedSameChain, expiringEffective);
        await db.SaveChangesAsync();

        var handler = new PriceListStatusTransitionHandler(db, NullLogger<PriceListStatusTransitionHandler>.Instance);

        // Simulated date: 2026-06-01
        var updatedCount = await handler.ExecuteAsync(new DateOnly(2026, 6, 1));

        Assert.Equal(3, updatedCount);
        Assert.Equal(PriceListStatus.Superseded, (await db.PriceLists.FindAsync(oldEffective.Id))!.Status);
        Assert.Equal(PriceListStatus.Effective, (await db.PriceLists.FindAsync(newApprovedSameChain.Id))!.Status);
        Assert.Equal(PriceListStatus.Expired, (await db.PriceLists.FindAsync(expiringEffective.Id))!.Status);
    }

    [Fact]
    public void DailyCronSchedule_ShouldMatchExpectedBusinessTime()
    {
        var schedule = DailyCronSchedule.Parse("5 0 * * *");
        Assert.True(schedule.Matches(new DateTimeOffset(2026, 12, 17, 0, 5, 0, TimeSpan.FromHours(7))));
        Assert.False(schedule.Matches(new DateTimeOffset(2026, 12, 17, 0, 6, 0, TimeSpan.FromHours(7))));
    }

    [Fact]
    public async Task ExecuteAsync_ShouldNotSupersedeOldVersion_WhenNewVersionOverlapsAnotherEffectiveChain()
    {
        await using var db = CreateDbContext();
        var contractId = Guid.NewGuid();
        var v1Id = Guid.NewGuid();

        var oldEffectiveInChain = new PriceList
        {
            Id = v1Id,
            Code = "BG-01",
            Name = "Bảng giá A v1",
            Scope = PriceListScope.Contract,
            ContractId = contractId,
            ServiceCategory = "PORT_HANDLING",
            ValidFrom = new DateOnly(2026, 1, 1),
            ValidTo = new DateOnly(2026, 6, 30),
            Version = 1,
            Status = PriceListStatus.Effective
        };

        var newApprovedSameChain = new PriceList
        {
            Id = Guid.NewGuid(),
            Code = "BG-01",
            Name = "Bảng giá A v2",
            Scope = PriceListScope.Contract,
            ContractId = contractId,
            ServiceCategory = " PORT_HANDLING ",
            ValidFrom = new DateOnly(2026, 6, 1),
            ValidTo = new DateOnly(2026, 12, 31),
            Version = 2,
            PreviousVersionId = v1Id,
            Status = PriceListStatus.Approved
        };

        var conflictingOtherChain = new PriceList
        {
            Id = Guid.NewGuid(),
            Code = "BG-02",
            Name = "Bảng giá B đang hiệu lực",
            Scope = PriceListScope.Contract,
            ContractId = contractId,
            ServiceCategory = "port_handling",
            ValidFrom = new DateOnly(2026, 7, 1),
            ValidTo = new DateOnly(2026, 12, 31),
            Version = 1,
            Status = PriceListStatus.Effective
        };

        db.PriceLists.AddRange(oldEffectiveInChain, newApprovedSameChain, conflictingOtherChain);
        await db.SaveChangesAsync();

        var handler = new PriceListStatusTransitionHandler(db, NullLogger<PriceListStatusTransitionHandler>.Instance);

        var updatedCount = await handler.ExecuteAsync(new DateOnly(2026, 6, 1));

        Assert.Equal(0, updatedCount);
        Assert.Equal(PriceListStatus.Effective, (await db.PriceLists.FindAsync(oldEffectiveInChain.Id))!.Status);
        Assert.Equal(PriceListStatus.Approved, (await db.PriceLists.FindAsync(newApprovedSameChain.Id))!.Status);
        Assert.Equal(PriceListStatus.Effective, (await db.PriceLists.FindAsync(conflictingOtherChain.Id))!.Status);
    }
}
