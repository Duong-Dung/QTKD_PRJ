using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Qtkd.BuildingBlocks.Contracts;
using Qtkd.BuildingBlocks.Persistence;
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

        services.AddScoped<ProductionPeriodService>();
        services.AddScoped<IProductionPeriodService>(sp => sp.GetRequiredService<ProductionPeriodService>());
        services.AddScoped<IBillingPeriodLookupService>(sp => sp.GetRequiredService<ProductionPeriodService>());

        return services;
    }
}
