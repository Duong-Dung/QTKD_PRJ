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
        var groupId = Guid.NewGuid();

        var oldEffective = new PriceList
        {
            Id = groupId,
            Code = "BG-01-v1",
            Name = "Bảng giá v1",
            ContractId = contractId,
            ServiceCategory = "Dịch vụ cảng",
            ValidFrom = new DateOnly(2026, 1, 1),
            ValidTo = new DateOnly(2026, 12, 31),
            Version = 1,
            VersionGroupId = groupId,
            Status = PriceListStatus.Effective
        };

        var newApprovedSameGroup = new PriceList
        {
            Id = Guid.NewGuid(),
            Code = "BG-01-v2",
            Name = "Bảng giá v2",
            ContractId = contractId,
            ServiceCategory = "Dịch vụ cảng",
            ValidFrom = new DateOnly(2026, 6, 1),
            ValidTo = new DateOnly(2026, 12, 31),
            Version = 2,
            VersionGroupId = groupId,
            PreviousVersionId = groupId,
            Status = PriceListStatus.Approved
        };

        var expiringEffective = new PriceList
        {
            Id = Guid.NewGuid(),
            Code = "BG-02-v1",
            Name = "Bảng giá hết hạn",
            ContractId = contractId,
            ServiceCategory = "Kho bãi",
            ValidFrom = new DateOnly(2026, 1, 1),
            ValidTo = new DateOnly(2026, 5, 31),
            Version = 1,
            VersionGroupId = Guid.NewGuid(),
            Status = PriceListStatus.Effective
        };

        db.PriceLists.AddRange(oldEffective, newApprovedSameGroup, expiringEffective);
        await db.SaveChangesAsync();

        var handler = new PriceListStatusTransitionHandler(db, NullLogger<PriceListStatusTransitionHandler>.Instance);

        // Simulated date: 2026-06-01
        var updatedCount = await handler.ExecuteAsync(new DateOnly(2026, 6, 1));

        Assert.Equal(3, updatedCount);
        Assert.Equal(PriceListStatus.Superseded, (await db.PriceLists.FindAsync(oldEffective.Id))!.Status);
        Assert.Equal(PriceListStatus.Effective, (await db.PriceLists.FindAsync(newApprovedSameGroup.Id))!.Status);
        Assert.Equal(PriceListStatus.Expired, (await db.PriceLists.FindAsync(expiringEffective.Id))!.Status);
    }

    [Fact]
    public void DailyCronSchedule_ShouldMatchExpectedBusinessTime()
    {
        var schedule = DailyCronSchedule.Parse("5 0 * * *");
        Assert.True(schedule.Matches(new DateTimeOffset(2026, 12, 17, 0, 5, 0, TimeSpan.FromHours(7))));
        Assert.False(schedule.Matches(new DateTimeOffset(2026, 12, 17, 0, 6, 0, TimeSpan.FromHours(7))));
    }
}
