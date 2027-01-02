using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Qtkd.BuildingBlocks.Contracts;
using Qtkd.BuildingBlocks.Outbox;
using Qtkd.BuildingBlocks.Persistence;
using Qtkd.Modules.Notification.Handlers;
using Qtkd.Modules.Notification.Options;
using Qtkd.Modules.Notification.Persistence;
using Qtkd.Modules.Notification.Services;

namespace Qtkd.Modules.Notification.Extensions;

public static class NotificationModuleExtensions
{
    public static IServiceCollection AddNotificationModule(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection")
            ?? PostgresDbContextOptions.FallbackConnectionString;

        services.Configure<ContractExpiryReminderOptions>(
            configuration.GetSection(ContractExpiryReminderOptions.SectionName));

        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.TryAddScoped<INotificationDocumentLookup>(_ => NullNotificationDocumentLookup.Instance);

        services.AddDbContext<NotificationDbContext>(options =>
            PostgresDbContextOptions.Configure(options, connectionString, "notifications"));

        services.AddScoped<INotificationService, NotificationService>();
        services.AddScoped<IContractExpiryReminderService, ContractExpiryReminderService>();
        services.AddHostedService<ContractExpiryReminderHostedService>();

        // Outbox Event Handlers cho luồng Workflow & E-Sign (TASK-102)
        services.AddScoped<IOutboxEventHandler, WorkflowStepAssignedNotificationHandler>();
        services.AddScoped<IOutboxEventHandler, WorkflowApprovedNotificationHandler>();
        services.AddScoped<IOutboxEventHandler, WorkflowRejectedNotificationHandler>();
        services.AddScoped<IOutboxEventHandler, WorkflowRevisionRequestedNotificationHandler>();
        services.AddScoped<IOutboxEventHandler, ESignSignedNotificationHandler>();
        services.AddScoped<IOutboxEventHandler, ESignFailedNotificationHandler>();
        services.AddScoped<IOutboxEventHandler, ESignCancelledNotificationHandler>();

        return services;
    }
}
