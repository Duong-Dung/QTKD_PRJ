using Microsoft.EntityFrameworkCore;
using Qtkd.Api.Persistence;
using Qtkd.BuildingBlocks.Persistence;
using Qtkd.BuildingBlocks.Workflow;
using Qtkd.Modules.Payments.Persistence;
using Qtkd.Modules.Production.Persistence;

namespace Qtkd.Api.Extensions;

public static class PersistenceExtensions
{
    public static IServiceCollection AddQtkdPersistence(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection")
            ?? PostgresDbContextOptions.FallbackConnectionString;

        services.AddDbContext<QtkdDbContext>(options =>
            PostgresDbContextOptions.Configure(options, connectionString, "public"));
        services.AddScoped<IWorkflowDocumentSummaryLookup, WorkflowDocumentSummaryLookup>();
        services.AddScoped<IWorkflowDecisionUnitOfWork, WorkflowDecisionUnitOfWork>();

        return services;
    }

    public static WebApplication ApplyQtkdMigrations(this WebApplication app)
    {
        var shouldMigrate = app.Configuration.GetValue<bool?>("Database:MigrateOnStartup")
            ?? app.Environment.IsDevelopment();

        if (!shouldMigrate)
        {
            return app;
        }

        using var scope = app.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<QtkdDbContext>().Database.Migrate();
        scope.ServiceProvider.GetRequiredService<ProductionDbContext>().Database.Migrate();
        scope.ServiceProvider.GetRequiredService<PaymentsDbContext>().Database.Migrate();

        return app;
    }

    /// <summary>
    /// Nạp dữ liệu mẫu mặc định (chỉ thực thi ở môi trường Development theo TASK-42).
    /// </summary>
    public static async Task<WebApplication> SeedQtkdDataAsync(this WebApplication app)
    {
        if (!app.Environment.IsDevelopment())
        {
            return app;
        }

        var shouldSeed = app.Configuration.GetValue<bool?>("Database:SeedOnStartup") ?? true;
        if (!shouldSeed)
        {
            return app;
        }

        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
        await QtkdDataSeeder.SeedAsync(db);
        return app;
    }
}
