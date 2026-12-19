using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Qtkd.BuildingBlocks.Contracts;
using Qtkd.BuildingBlocks.Persistence;
using Qtkd.Modules.Production.Periods;
using Qtkd.Modules.Production.Persistence;
using Qtkd.Modules.Production.Services;

namespace Qtkd.Modules.Production.Extensions;

public static class ProductionModuleExtensions
{
    public static IServiceCollection AddProductionModule(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection")
            ?? PostgresDbContextOptions.FallbackConnectionString;

        services.AddDbContext<ProductionDbContext>(options =>
            PostgresDbContextOptions.Configure(options, connectionString, "production"));

        services.AddScoped<Services.ProductionPeriodService>();
        services.AddScoped<IProductionPeriodService>(sp => sp.GetRequiredService<Services.ProductionPeriodService>());
        services.AddScoped<IBillingPeriodLookupService>(sp => sp.GetRequiredService<Services.ProductionPeriodService>());
        services.AddScoped<IProductionRecordLookupService, ProductionRecordLookupService>();

        services.AddScoped<ProductionService>();
        services.AddScoped<ProductionCsvImportService>();
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.AddScoped<ProductionPeriodAccess>();
        services.AddScoped<Periods.ProductionPeriodService>();
        services.TryAddScoped<IProductionPeriodStore, UnavailableProductionPeriodStore>();
        services.TryAddScoped<IProductionPeriodPaymentGuard, UnavailableProductionPeriodPaymentGuard>();
        services.TryAddScoped<IProductionPeriodGuard, ProductionPeriodRecordGuard>();

        return services;
    }
}
