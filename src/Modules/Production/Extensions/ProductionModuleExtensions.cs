using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Qtkd.Modules.Production.Persistence;
using Qtkd.Modules.Production.Services;
using Qtkd.BuildingBlocks.Persistence;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Qtkd.Modules.Production.Periods;

namespace Qtkd.Modules.Production.Extensions;

public static class ProductionModuleExtensions
{
    public static IServiceCollection AddProductionModule(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection") 
            ?? "Host=localhost;Port=5432;Database=qtkd_db;Username=postgres;Password=postgres";

        services.AddDbContext<ProductionDbContext>(options =>
            PostgresDbContextOptions.Configure(options, connectionString));
        services.AddScoped<ProductionService>();
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.AddScoped<ProductionPeriodAccess>();
        services.AddScoped<ProductionPeriodService>();
        services.TryAddScoped<IProductionPeriodStore, UnavailableProductionPeriodStore>();
        services.TryAddScoped<IProductionPeriodPaymentGuard, UnavailableProductionPeriodPaymentGuard>();
        services.TryAddScoped<IProductionPeriodGuard, ProductionPeriodRecordGuard>();

        return services;
    }
}
