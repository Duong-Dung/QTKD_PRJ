using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Qtkd.BuildingBlocks.Auditing;
using Qtkd.BuildingBlocks.Persistence;
using Qtkd.Modules.Audit.Persistence;

namespace Qtkd.Modules.Audit.Extensions;

public static class AuditModuleExtensions
{
    public static IServiceCollection AddAuditModule(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection")
            ?? PostgresDbContextOptions.FallbackConnectionString;

        services.AddHttpContextAccessor();
        services.TryAddSingleton<AuditSaveChangesInterceptor>();

        services.AddDbContext<AuditDbContext>(options =>
            PostgresDbContextOptions.Configure(options, connectionString, "audit"));

        return services;
    }
}
