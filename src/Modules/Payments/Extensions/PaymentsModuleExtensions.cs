using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Qtkd.BuildingBlocks.Contracts;
using Qtkd.BuildingBlocks.Persistence;
using Qtkd.BuildingBlocks.Workflow;
using Qtkd.Modules.Payments.Persistence;
using Qtkd.Modules.Payments.Reconciliation;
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

        services.AddScoped<PaymentCalculator>();
        services.AddScoped<PaymentStatementService>();
        services.AddScoped<IPaymentStatementService>(sp => sp.GetRequiredService<PaymentStatementService>());
        services.AddScoped<IPaymentPeriodUsageChecker>(sp => sp.GetRequiredService<PaymentStatementService>());
        services.AddScoped<IWorkflowEntityStatusSyncHandler>(sp => sp.GetRequiredService<PaymentStatementService>());

        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.TryAddScoped<IPaymentWorkflowStore, UnavailablePaymentWorkflowStore>();
        services.AddScoped<PaymentWorkflowSubject>();
        services.AddScoped<IWorkflowSubject>(sp => sp.GetRequiredService<PaymentWorkflowSubject>());
        services.AddScoped<PaymentReconciliationService>();
        return services;
    }
}
