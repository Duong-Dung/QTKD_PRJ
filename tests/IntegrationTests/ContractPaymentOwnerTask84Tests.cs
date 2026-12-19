using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Qtkd.Api.Persistence;
using Qtkd.BuildingBlocks.Persistence;
using Qtkd.Modules.Contracts.Persistence;

namespace Qtkd.IntegrationTests;

/// <summary>
/// TASK-84: Kiểm tra cột payment_owner_user_id, index ix_contracts_payment_owner_user_id
/// và dữ liệu người dùng mẫu Kế toán / Khai thác.
/// </summary>
[Trait("Task", "84")]
public class ContractPaymentOwnerTask84Tests(QtkdWebApplicationFactory factory)
    : IClassFixture<QtkdWebApplicationFactory>
{
    [Fact]
    public void ContractsModel_ShouldDefinePaymentOwnerUserIdColumnAndIndex()
    {
        using var _ = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ContractsDbContext>();

        var entityType = db.Model.FindEntityType(typeof(Qtkd.Modules.Contracts.Entities.Contract));
        Assert.NotNull(entityType);

        var property = entityType!.FindProperty(nameof(Qtkd.Modules.Contracts.Entities.Contract.PaymentOwnerUserId));
        Assert.NotNull(property);
        Assert.True(property!.IsNullable);

        var index = entityType.GetIndexes()
            .FirstOrDefault(i => i.Properties.Any(p => p.Name == nameof(Qtkd.Modules.Contracts.Entities.Contract.PaymentOwnerUserId)));
        Assert.NotNull(index);
        Assert.Equal("ix_contracts_payment_owner_user_id", index!.GetDatabaseName());
    }

    [Fact]
    public void QtkdDbContext_ShouldHaveNoPendingModelChanges_AndGeneratePaymentOwnerMigrationSql()
    {
        var options = new DbContextOptionsBuilder<QtkdDbContext>();
        PostgresDbContextOptions.Configure(
            options,
            PostgresDbContextOptions.FallbackConnectionString,
            "public");

        using var db = new QtkdDbContext(options.Options);
        Assert.False(db.Database.HasPendingModelChanges());

        var sql = db.GetService<IMigrator>().GenerateScript();
        Assert.Contains("payment_owner_user_id", sql);
        Assert.Contains("ix_contracts_payment_owner_user_id", sql);
        Assert.Contains("fk_contracts_users_payment_owner_user_id", sql);
    }

    [Fact]
    public async Task Seeder_ShouldSeedAccountingManagerTwoAccountantsAndOperationsUsers()
    {
        using var _ = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();

        var users = await db.Users
            .Include(u => u.Department)
            .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role)
            .AsNoTracking()
            .ToListAsync();

        // 1. Quản lý Kế toán
        var accountingManager = users.SingleOrDefault(u => u.Username == "tp_ketoan");
        Assert.NotNull(accountingManager);
        Assert.True(accountingManager!.IsActive);
        Assert.Equal("TCKT", accountingManager.Department?.Code);
        Assert.Contains(accountingManager.UserRoles, ur => ur.Role?.Code == "MANAGER");

        // 2. 2 nhân viên Kế toán
        var accountant1 = users.SingleOrDefault(u => u.Username == "nv_ketoan_1");
        var accountant2 = users.SingleOrDefault(u => u.Username == "nv_ketoan_2");
        Assert.NotNull(accountant1);
        Assert.NotNull(accountant2);
        Assert.True(accountant1!.IsActive && accountant2!.IsActive);
        Assert.Equal("TCKT", accountant1.Department?.Code);
        Assert.Equal("TCKT", accountant2.Department?.Code);
        Assert.Contains(accountant1.UserRoles, ur => ur.Role?.Code == "STAFF");
        Assert.Contains(accountant2.UserRoles, ur => ur.Role?.Code == "STAFF");

        // 3. Ít nhất 2 người ở Khai thác
        var opsUsers = users.Where(u => u.Department?.Code == "KT" && u.IsActive).ToList();
        Assert.True(opsUsers.Count >= 2);
        Assert.Contains(opsUsers, u => u.Username == "nv_khaithac");
        Assert.Contains(opsUsers, u => u.Username == "nv_khaithac_2");
        Assert.Contains(opsUsers, u => u.Username == "tp_khaithac");
    }
}
