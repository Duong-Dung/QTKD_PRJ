using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Qtkd.BuildingBlocks.Persistence;
using Qtkd.BuildingBlocks.Workflow;
using Qtkd.Modules.Workflow.Authorization;
using Qtkd.Modules.Workflow.Persistence;
using Qtkd.Modules.Workflow.Services;

namespace Qtkd.Modules.Workflow.Extensions;

public static class WorkflowModuleExtensions
{
    public static IServiceCollection AddWorkflowModule(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection")
            ?? PostgresDbContextOptions.FallbackConnectionString;

        services.AddDbContext<WorkflowDbContext>(options =>
            PostgresDbContextOptions.Configure(options, connectionString, "public"));

        services.AddScoped<IWorkflowAssigneeResolver, WorkflowAssigneeResolver>();
        services.AddScoped<IWorkflowSubmissionClient, WorkflowSubmissionService>();
        services.AddScoped<IWorkflowTimelineService, WorkflowTimelineService>();
        services.AddScoped<WorkflowConfigurationService>();
        services.AddScoped<WorkflowInboxService>();
        services.AddScoped<WorkflowDecisionService>();
        services.AddScoped<IAuthorizationHandler, WorkflowStepAssigneeHandler>();
        services.AddAuthorization(options =>
        {
            options.AddPolicy("WorkflowConfigure", policy =>
                policy.RequireAuthenticatedUser().RequireAssertion(context =>
                    context.User.IsInRole("ADMIN") || context.User.HasClaim("permission", "workflow.configure")));

            options.AddPolicy(WorkflowStepAssigneeHandler.PolicyName, policy =>
                policy.RequireAuthenticatedUser()
                    .AddRequirements(new WorkflowStepAssigneeRequirement()));
        });

        return services;
    }
}
