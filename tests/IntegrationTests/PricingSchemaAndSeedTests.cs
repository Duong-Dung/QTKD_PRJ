using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Qtkd.Api.Extensions;
using Qtkd.Api.Persistence;
using Qtkd.BuildingBlocks.Persistence;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Pricing.Entities;
using Qtkd.Modules.Pricing.Persistence;

namespace Qtkd.IntegrationTests;

public class PricingSchemaAndSeedTests
{
    private static QtkdDbContext CreateDesignModelContext()
    {
        var options = new DbContextOptionsBuilder<QtkdDbContext>();
        PostgresDbContextOptions.Configure(
            options,
            PostgresDbContextOptions.FallbackConnectionString,
            "public");
        return new QtkdDbContext(options.Options);
    }

    [Fact]
    public void QtkdDbContext_ShouldMapAllPricingAndServiceCatalogTablesWithNoPendingChanges()
    {
        using var db = CreateDesignModelContext();
        Assert.False(db.Database.HasPendingModelChanges());

        var tables = db.Model.GetEntityTypes()
            .Select(t => t.GetTableName())
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct()
            .ToHashSet();

        Assert.Contains("service_categories", tables);
        Assert.Contains("units_of_measure", tables);
        Assert.Contains("service_catalog_items", tables);
        Assert.Contains("price_lists", tables);
        Assert.Contains("price_items", tables);
    }

    [Fact]
    public void QtkdDbContext_ShouldConfigurePricingConstraintsAndCrossModuleForeignKeys()
    {
        using var db = CreateDesignModelContext();
        var migrator = db.GetService<IMigrator>();
        var sqlScript = migrator.GenerateScript();

        Assert.Contains("CREATE TABLE public.service_categories", sqlScript);
        Assert.Contains("CREATE TABLE public.units_of_measure", sqlScript);
        Assert.Contains("CREATE TABLE public.service_catalog_items", sqlScript);
        Assert.Contains("CREATE TABLE public.price_lists", sqlScript);
        Assert.Contains("CREATE TABLE public.price_items", sqlScript);

        Assert.Contains("ck_price_lists_valid_dates", sqlScript);
        Assert.Contains("ck_price_lists_scope_target", sqlScript);
        Assert.Contains("ck_price_lists_status", sqlScript);
        Assert.Contains("ck_price_items_unit_price", sqlScript);

        var priceListEntity = db.Model.FindEntityType(typeof(PriceList))!;
        Assert.False(priceListEntity.FindProperty(nameof(PriceList.ContractId))!.IsNullable);
        var priceListFks = priceListEntity
            .GetForeignKeys()
            .Select(fk => fk.GetConstraintName())
            .ToHashSet();

        Assert.Contains("fk_price_lists_contracts_contract_id", priceListFks);
        Assert.Contains("fk_price_lists_customers_customer_id", priceListFks);
        Assert.Contains("fk_price_lists_service_category_id", priceListFks);
        Assert.Contains("fk_price_lists_previous_version_id", priceListFks);
    }

    [Fact]
    public void PricingDbContext_ShouldMapAllFivePricingEntitiesConsistently()
    {
        var options = new DbContextOptionsBuilder<PricingDbContext>();
        PostgresDbContextOptions.Configure(
            options,
            PostgresDbContextOptions.FallbackConnectionString,
            "public");

        using var pricingDb = new PricingDbContext(options.Options);
        var tables = pricingDb.Model.GetEntityTypes()
            .Select(t => t.GetTableName())
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct()
            .ToHashSet();

        Assert.Equal(5, tables.Count);
        Assert.Contains("service_categories", tables);
        Assert.Contains("units_of_measure", tables);
        Assert.Contains("service_catalog_items", tables);
        Assert.Contains("price_lists", tables);
        Assert.Contains("price_items", tables);
    }

    [Fact]
    public async Task SeedQtkdDataAsync_InDevelopment_ShouldSeedPricingCatalogIdempotently()
    {
        var dbName = $"PricingSeed_{Guid.NewGuid()}";
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Development
        });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Database:SeedOnStartup"] = "true",
            ["Database:MigrateOnStartup"] = "true"
        });
        builder.Services.AddDbContext<QtkdDbContext>(options =>
            options.UseInMemoryDatabase(dbName));

        await using var app = builder.Build();
        await app.SeedQtkdDataAsync();
        using (var seedScope = app.Services.CreateScope())
        {
            var seedDb = seedScope.ServiceProvider.GetRequiredService<QtkdDbContext>();
            seedDb.Contracts.Add(new Contract
            {
                Id = Guid.NewGuid(),
                Code = "HD-PRICING-SEED",
                CustomerId = QtkdDataSeeder.Ids.CustomerBienDong,
                OwnerUserId = QtkdDataSeeder.Ids.UserAdmin,
                Title = "Hợp đồng phục vụ seed bảng giá",
                EffectiveFrom = new DateOnly(2026, 1, 1),
                EffectiveTo = new DateOnly(2026, 12, 31),
                ContractValue = 0
            });
            await seedDb.SaveChangesAsync();
        }
        // Gọi lại lần 2 để kiểm tra tính idempotent
        await app.SeedQtkdDataAsync();

        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();

        Assert.Equal(5, await db.UnitsOfMeasure.CountAsync());
        Assert.Equal(5, await db.ServiceCategories.CountAsync());
        Assert.Equal(7, await db.ServiceCatalogItems.CountAsync());

        var samplePriceList = await db.PriceLists
            .Include(p => p.Items)
            .SingleOrDefaultAsync(p => p.Code == "BG-2026-0001" && p.Version == 1);

        Assert.NotNull(samplePriceList);
        Assert.Equal(PriceListScope.Contract, samplePriceList.Scope);
        Assert.NotEqual(Guid.Empty, samplePriceList.ContractId);
        Assert.Equal(QtkdDataSeeder.Ids.CustomerBienDong, samplePriceList.CustomerId);
        Assert.Equal(PriceListStatus.Effective, samplePriceList.Status);
        Assert.Equal(2, samplePriceList.Items.Count);
    }
}
