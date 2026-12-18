using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Qtkd.Modules.Payments.Persistence;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Qtkd.BuildingBlocks.Workflow;
using Qtkd.Modules.Payments.Reconciliation;

namespace Qtkd.Modules.Payments.Extensions;

public static class PaymentsModuleExtensions
{
    public static IServiceCollection AddPaymentsModule(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection") 
            ?? "Host=localhost;Port=5432;Database=qtkd_db;Username=postgres;Password=postgres";

        services.AddDbContext<PaymentsDbContext>(options =>
            options.UseNpgsql(connectionString, npgsql =>
            {
                npgsql.MigrationsHistoryTable("__EFMigrationsHistory", "payments");
            }));

        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.TryAddScoped<IPaymentWorkflowStore, UnavailablePaymentWorkflowStore>();
        services.AddScoped<PaymentWorkflowSubject>();
        services.AddScoped<IWorkflowSubject>(sp => sp.GetRequiredService<PaymentWorkflowSubject>());
        services.AddScoped<PaymentReconciliationService>();
        return services;
    }
}
