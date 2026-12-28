using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Qtkd.BuildingBlocks.Auditing;
using Qtkd.BuildingBlocks.Contracts;
using Qtkd.BuildingBlocks.Persistence;
using Qtkd.BuildingBlocks.Scheduling;
using Qtkd.BuildingBlocks.Workflow;
using Qtkd.Modules.Pricing.Persistence;
using Qtkd.Modules.Pricing.Services;
using Qtkd.Modules.Pricing.Workflow;

namespace Qtkd.Modules.Pricing.Extensions;

public static class PricingModuleExtensions
{
    public static IServiceCollection AddPricingModule(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection")
            ?? PostgresDbContextOptions.FallbackConnectionString;

        services.AddDbContext<PricingDbContext>((sp, options) =>
        {
            PostgresDbContextOptions.Configure(options, connectionString, "public");
            if (sp.GetService<AuditSaveChangesInterceptor>() is { } auditInterceptor)
            {
                options.AddInterceptors(auditInterceptor);
            }
        });

        services.AddScoped<PricingService>();
        services.AddScoped<IPricingService>(sp => sp.GetRequiredService<PricingService>());
        services.AddScoped<IPricingUsageTracker>(sp => sp.GetRequiredService<PricingService>());
        services.AddScoped<IPricingAddendumApplier>(sp => sp.GetRequiredService<PricingService>());
        services.AddScoped<IPricingBillingLookupService, PricingBillingLookupService>();
        services.AddScoped<IDailyStatusTransitionHandler, PriceListStatusTransitionHandler>();

        services.AddScoped<PriceListWorkflowSubject>();
        services.AddScoped<IWorkflowSubject>(provider => provider.GetRequiredService<PriceListWorkflowSubject>());
        services.AddScoped<PriceListWorkflowService>();
        return services;
    }
}
