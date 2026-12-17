using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Qtkd.BuildingBlocks.Contracts;
using Qtkd.BuildingBlocks.Persistence;
using Qtkd.BuildingBlocks.Scheduling;
using Qtkd.Modules.Pricing.Persistence;
using Qtkd.Modules.Pricing.Services;

namespace Qtkd.Modules.Pricing.Extensions;

public static class PricingModuleExtensions
{
    public static IServiceCollection AddPricingModule(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection")
            ?? PostgresDbContextOptions.FallbackConnectionString;

        services.AddDbContext<PricingDbContext>(options =>
            PostgresDbContextOptions.Configure(options, connectionString, "pricing"));

        services.AddScoped<PricingService>();
        services.AddScoped<IPricingService>(sp => sp.GetRequiredService<PricingService>());
        services.AddScoped<IPricingUsageTracker>(sp => sp.GetRequiredService<PricingService>());
        services.AddScoped<IDailyStatusTransitionHandler, PriceListStatusTransitionHandler>();

        return services;
    }
}
