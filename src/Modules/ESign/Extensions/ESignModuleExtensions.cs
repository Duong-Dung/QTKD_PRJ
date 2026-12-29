using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Qtkd.BuildingBlocks.Auditing;
using Qtkd.BuildingBlocks.Outbox;
using Qtkd.BuildingBlocks.Persistence;
using Qtkd.Modules.ESign.Persistence;
using Qtkd.Modules.ESign.Services;

namespace Qtkd.Modules.ESign.Extensions;

public static class ESignModuleExtensions
{
    public static IServiceCollection AddESignModule(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection")
            ?? PostgresDbContextOptions.FallbackConnectionString;

        services.Configure<ESignOptions>(configuration.GetSection(ESignOptions.SectionName));
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.TryAddSingleton<ISimulatedESignProvider, SimulatedESignProvider>();

        services.AddDbContext<ESignDbContext>((sp, options) =>
        {
            PostgresDbContextOptions.Configure(options, connectionString, "esign");
            if (sp.GetService<AuditSaveChangesInterceptor>() is { } auditInterceptor)
            {
                options.AddInterceptors(auditInterceptor);
            }
        });

        services.AddScoped<IESignService, ESignService>();
        services.AddScoped<IOutboxEventHandler, ESignDispatchOutboxHandler>();

        return services;
    }
}
