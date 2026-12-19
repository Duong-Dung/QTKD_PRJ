using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Qtkd.BuildingBlocks.Contracts;
using Qtkd.BuildingBlocks.Persistence;
using Qtkd.Modules.Payments.Persistence;
using Qtkd.Modules.Payments.Services;

namespace Qtkd.Modules.Payments.Extensions;

public static class PaymentsModuleExtensions
{
    public static IServiceCollection AddPaymentsModule(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection")
            ?? PostgresDbContextOptions.FallbackConnectionString;

        services.AddDbContext<PaymentsDbContext>(options =>
            PostgresDbContextOptions.Configure(options, connectionString, "payments"));

        services.AddScoped<PaymentStatementService>();
        services.AddScoped<IPaymentStatementService>(sp => sp.GetRequiredService<PaymentStatementService>());
        services.AddScoped<IPaymentPeriodUsageChecker>(sp => sp.GetRequiredService<PaymentStatementService>());
        services.AddScoped<IWorkflowEntityStatusSyncHandler>(sp => sp.GetRequiredService<PaymentStatementService>());

        return services;
    }
}
