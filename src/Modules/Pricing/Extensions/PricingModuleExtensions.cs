using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Qtkd.BuildingBlocks.Persistence;
using Qtkd.Modules.Pricing.Persistence;

namespace Qtkd.Modules.Pricing.Extensions;

public static class PricingModuleExtensions
{
    public static IServiceCollection AddPricingModule(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection")
            ?? PostgresDbContextOptions.FallbackConnectionString;

        services.AddDbContext<PricingDbContext>(options =>
            PostgresDbContextOptions.Configure(options, connectionString, "public"));

        return services;
    }
}
