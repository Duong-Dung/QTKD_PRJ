using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Qtkd.Api.Persistence;
using Qtkd.BuildingBlocks.Outbox;
using Qtkd.Modules.Audit.Persistence;
using Qtkd.Modules.Contracts.Persistence;
using Qtkd.Modules.Customers.Persistence;
using Qtkd.Modules.ESign.Persistence;
using Qtkd.Modules.Identity.Persistence;
using Qtkd.Modules.Notification.Persistence;
using Qtkd.Modules.Payments.Persistence;
using Qtkd.Modules.Pricing.Persistence;
using Qtkd.Modules.Production.Persistence;
using Qtkd.Modules.Workflow.Persistence;

namespace Qtkd.IntegrationTests;

public class QtkdWebApplicationFactory : WebApplicationFactory<Program>
{
    private readonly string _dbName = $"IntegrationTests_Db_{Guid.NewGuid()}";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Database:MigrateOnStartup", "false");
        builder.UseSetting("DailyStatusTransition:Enabled", "false");
        builder.UseSetting("Outbox:Enabled", "false");
        builder.UseEnvironment("Development");
        builder.ConfigureTestServices(services =>
        {
            var inMemoryServiceProvider = new ServiceCollection()
                .AddEntityFrameworkInMemoryDatabase()
                .BuildServiceProvider();

            ReplaceWithInMemory<CustomersDbContext>(services, _dbName, inMemoryServiceProvider);
            ReplaceWithInMemory<QtkdDbContext>(services, _dbName, inMemoryServiceProvider);
            ReplaceWithInMemory<IdentityDbContext>(services, _dbName, inMemoryServiceProvider);
            ReplaceWithInMemory<ContractsDbContext>(services, _dbName, inMemoryServiceProvider);
            ReplaceWithInMemory<WorkflowDbContext>(services, _dbName, inMemoryServiceProvider);
            ReplaceWithInMemory<PricingDbContext>(services, _dbName, inMemoryServiceProvider);
            ReplaceWithInMemory<ProductionDbContext>(services, _dbName, inMemoryServiceProvider);
            ReplaceWithInMemory<PaymentsDbContext>(services, _dbName, inMemoryServiceProvider);
            ReplaceWithInMemory<AuditDbContext>(services, _dbName, inMemoryServiceProvider);
            ReplaceWithInMemory<ESignDbContext>(services, _dbName, inMemoryServiceProvider);
            ReplaceWithInMemory<NotificationDbContext>(services, _dbName, inMemoryServiceProvider);
            ReplaceWithInMemory<OutboxDbContext>(services, _dbName, inMemoryServiceProvider);
        });
    }

    private static void ReplaceWithInMemory<TContext>(
        IServiceCollection services,
        string dbName,
        IServiceProvider inMemoryServiceProvider)
        where TContext : DbContext
    {
        services.RemoveAll<DbContextOptions<TContext>>();
        services.RemoveAll<IDbContextOptionsConfiguration<TContext>>();
        services.AddDbContext<TContext>(options =>
            options.UseInMemoryDatabase(dbName).UseInternalServiceProvider(inMemoryServiceProvider));
    }
}
