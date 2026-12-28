using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Qtkd.Modules.Payments.Entities;
using Qtkd.Modules.Payments.Persistence;

namespace Qtkd.UnitTests;

public class PaymentSchemaUnitTests
{
    private static PaymentsDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<PaymentsDbContext>()
            .UseInMemoryDatabase($"PaymentSchemaTests_{Guid.NewGuid()}")
            .Options;
        return new PaymentsDbContext(options);
    }

    [Fact]
    public void PaymentsModel_ShouldMapStatements_Lines_PartialUniqueIndex_AndCheckConstraints()
    {
        using var db = CreateDbContext();
        var model = db.GetService<IDesignTimeModel>().Model;

        var statementEntity = model.FindEntityType(typeof(PaymentStatement));
        Assert.NotNull(statementEntity);
        Assert.Equal("payment_statements", statementEntity!.GetTableName());
        Assert.Equal("payments", statementEntity.GetSchema());

        var activeIndex = statementEntity.GetIndexes()
            .SingleOrDefault(i => i.GetDatabaseName() == "ix_payment_statements_active_contract_period");
        Assert.NotNull(activeIndex);
        Assert.True(activeIndex!.IsUnique);
        Assert.Equal(["ContractId", "PeriodId"], activeIndex.Properties.Select(p => p.Name).ToArray());
        Assert.Equal("status <> 'Cancelled' AND is_adjustment = false", activeIndex.GetFilter());

        var statementChecks = statementEntity.GetCheckConstraints().Select(c => c.Name).ToHashSet();
        Assert.Contains("ck_payment_statements_status", statementChecks);
        Assert.Contains("ck_payment_statements_amounts", statementChecks);

        var statusSql = statementEntity.GetCheckConstraints().Single(c => c.Name == "ck_payment_statements_status").Sql;
        Assert.Contains("'Draft'", statusSql);
        Assert.Contains("'Calculated'", statusSql);
        Assert.Contains("'Reconciled'", statusSql);
        Assert.Contains("'Submitted'", statusSql);
        Assert.Contains("'Approved'", statusSql);
        Assert.Contains("'Cancelled'", statusSql);

        var createdByProp = statementEntity.FindProperty(nameof(PaymentStatement.CreatedBy));
        var updatedByProp = statementEntity.FindProperty(nameof(PaymentStatement.UpdatedBy));
        Assert.Equal(typeof(Guid?), createdByProp?.ClrType);
        Assert.Equal(typeof(Guid?), updatedByProp?.ClrType);

        var lineEntity = model.FindEntityType(typeof(PaymentLine));
        Assert.NotNull(lineEntity);
        Assert.Equal("payment_lines", lineEntity!.GetTableName());
        Assert.Equal("payments", lineEntity.GetSchema());
        Assert.Contains("ck_payment_lines_values", lineEntity.GetCheckConstraints().Select(c => c.Name));
    }
}
