using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Qtkd.BuildingBlocks.Persistence;
using Qtkd.Modules.Pricing.Persistence;
using Qtkd.Modules.Pricing.Workflow;
using Qtkd.BuildingBlocks.Workflow;

namespace Qtkd.Modules.Pricing.Extensions;

public static class PricingModuleExtensions
{
    public static IServiceCollection AddPricingModule(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection")
            ?? PostgresDbContextOptions.FallbackConnectionString;

        services.AddDbContext<PricingDbContext>(options =>
            PostgresDbContextOptions.Configure(options, connectionString, "public"));

        services.AddScoped<PriceListWorkflowSubject>();
        services.AddScoped<IWorkflowSubject>(provider => provider.GetRequiredService<PriceListWorkflowSubject>());
        services.AddScoped<PriceListWorkflowService>();
        return services;
    }
}
