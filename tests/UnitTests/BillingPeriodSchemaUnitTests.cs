using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Qtkd.Modules.Production.Entities;
using Qtkd.Modules.Production.Persistence;

namespace Qtkd.UnitTests;

public class BillingPeriodSchemaUnitTests
{
    private static ProductionDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<ProductionDbContext>()
            .UseInMemoryDatabase($"BillingPeriodSchemaTests_{Guid.NewGuid()}")
            .Options;
        return new ProductionDbContext(options);
    }

    [Fact]
    public void ProductionModel_ShouldMapBillingPeriods_UnlockLogs_AndCheckConstraints()
    {
        using var db = CreateDbContext();
        var model = db.GetService<IDesignTimeModel>().Model;

        var periodEntity = model.FindEntityType(typeof(ProductionPeriod));
        Assert.NotNull(periodEntity);
        Assert.Equal("billing_periods", periodEntity!.GetTableName());
        Assert.Equal("production", periodEntity.GetSchema());

        var checkNames = periodEntity.GetCheckConstraints().Select(c => c.Name).ToHashSet();
        Assert.Contains("ck_billing_periods_valid_dates", checkNames);
        Assert.Contains("ck_billing_periods_status", checkNames);

        var statusCheck = periodEntity.GetCheckConstraints().Single(c => c.Name == "ck_billing_periods_status");
        Assert.Contains("'Open'", statusCheck.Sql);
        Assert.Contains("'Closed'", statusCheck.Sql);

        var createdByProp = periodEntity.FindProperty(nameof(ProductionPeriod.CreatedBy));
        var updatedByProp = periodEntity.FindProperty(nameof(ProductionPeriod.UpdatedBy));
        Assert.Equal(typeof(Guid?), createdByProp?.ClrType);
        Assert.Equal(typeof(Guid?), updatedByProp?.ClrType);

        var codeIndex = periodEntity.GetIndexes()
            .SingleOrDefault(i => i.Properties.Select(p => p.Name).SequenceEqual(["ContractId", "PeriodCode"]));
        Assert.NotNull(codeIndex);
        Assert.True(codeIndex!.IsUnique);

        var unlockLogEntity = model.FindEntityType(typeof(BillingPeriodUnlockLog));
        Assert.NotNull(unlockLogEntity);
        Assert.Equal("billing_period_unlock_logs", unlockLogEntity!.GetTableName());
        Assert.Equal("production", unlockLogEntity.GetSchema());
    }
}
