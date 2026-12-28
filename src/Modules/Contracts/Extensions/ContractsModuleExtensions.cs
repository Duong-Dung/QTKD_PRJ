using FluentValidation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Qtkd.BuildingBlocks.Auditing;
using Qtkd.BuildingBlocks.Contracts;
using Qtkd.BuildingBlocks.Events;
using Qtkd.BuildingBlocks.Persistence;
using Qtkd.BuildingBlocks.Scheduling;
using Qtkd.BuildingBlocks.Workflow;
using Qtkd.Modules.Contracts.Persistence;
using Qtkd.Modules.Contracts.Services;
using Qtkd.Modules.Contracts.Validators;
using Qtkd.Modules.Contracts.Accountants;

namespace Qtkd.Modules.Contracts.Extensions;

public static class ContractsModuleExtensions
{
    public static IServiceCollection AddContractsModule(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection")
            ?? PostgresDbContextOptions.FallbackConnectionString;

        services.AddDbContext<ContractsDbContext>((sp, options) =>
        {
            PostgresDbContextOptions.Configure(options, connectionString);
            if (sp.GetService<AuditSaveChangesInterceptor>() is { } auditInterceptor)
            {
                options.AddInterceptors(auditInterceptor);
            }
        });

        // Đăng ký FluentValidation & Domain Event Publisher
        services.AddValidatorsFromAssemblyContaining<CreateContractValidator>();
        services.TryAddScoped<IDomainEventPublisher, InProcessDomainEventPublisher>();

        // Đăng ký Service nghiệp vụ
        services.AddScoped<IContractCodeGenerator, ContractCodeGenerator>();
        services.AddScoped<IContractService, ContractService>();
        services.AddScoped<IContractLookupService, ContractLookupService>();
        services.AddScoped<IAddendumService, AddendumService>();
        services.AddScoped<IAddendumApplicationService, AddendumApplicationService>();
        services.AddScoped<IContractStatusSyncService, ContractStatusSyncService>();
        services.AddScoped<IDailyStatusTransitionHandler, ContractStatusTransitionHandler>();
        services.AddScoped<ContractAccountantAccess>();
        services.AddScoped<ContractAccountantService>();
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.TryAddScoped<IContractAccountantStore, EfContractAccountantStore>();
        services.TryAddScoped<IContractPaymentOwnerGuard, ContractPaymentOwnerGuard>();

        return services;
    }
}
