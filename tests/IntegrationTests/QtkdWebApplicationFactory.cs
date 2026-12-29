using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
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

            services.RemoveAll<DbContextOptions<CustomersDbContext>>();
            services.AddDbContext<CustomersDbContext>(options =>
                options.UseInMemoryDatabase(_dbName).UseInternalServiceProvider(inMemoryServiceProvider));

            services.RemoveAll<DbContextOptions<QtkdDbContext>>();
            services.AddDbContext<QtkdDbContext>(options =>
                options.UseInMemoryDatabase(_dbName).UseInternalServiceProvider(inMemoryServiceProvider));

            services.RemoveAll<DbContextOptions<IdentityDbContext>>();
            services.AddDbContext<IdentityDbContext>(options =>
                options.UseInMemoryDatabase(_dbName).UseInternalServiceProvider(inMemoryServiceProvider));

            services.RemoveAll<DbContextOptions<ContractsDbContext>>();
            services.AddDbContext<ContractsDbContext>(options =>
                options.UseInMemoryDatabase(_dbName).UseInternalServiceProvider(inMemoryServiceProvider));

            services.RemoveAll<DbContextOptions<WorkflowDbContext>>();
            services.AddDbContext<WorkflowDbContext>(options =>
                options.UseInMemoryDatabase(_dbName).UseInternalServiceProvider(inMemoryServiceProvider));

            services.RemoveAll<DbContextOptions<PricingDbContext>>();
            services.AddDbContext<PricingDbContext>(options =>
                options.UseInMemoryDatabase(_dbName).UseInternalServiceProvider(inMemoryServiceProvider));

            services.RemoveAll<DbContextOptions<ProductionDbContext>>();
            services.AddDbContext<ProductionDbContext>(options =>
                options.UseInMemoryDatabase(_dbName).UseInternalServiceProvider(inMemoryServiceProvider));

            services.RemoveAll<DbContextOptions<PaymentsDbContext>>();
            services.AddDbContext<PaymentsDbContext>(options =>
                options.UseInMemoryDatabase(_dbName).UseInternalServiceProvider(inMemoryServiceProvider));

            services.RemoveAll<DbContextOptions<AuditDbContext>>();
            services.AddDbContext<AuditDbContext>(options =>
                options.UseInMemoryDatabase(_dbName).UseInternalServiceProvider(inMemoryServiceProvider));

            services.RemoveAll<DbContextOptions<ESignDbContext>>();
            services.AddDbContext<ESignDbContext>(options =>
                options.UseInMemoryDatabase(_dbName).UseInternalServiceProvider(inMemoryServiceProvider));

            services.RemoveAll<DbContextOptions<NotificationDbContext>>();
            services.AddDbContext<NotificationDbContext>(options =>
                options.UseInMemoryDatabase(_dbName).UseInternalServiceProvider(inMemoryServiceProvider));

            services.RemoveAll<DbContextOptions<OutboxDbContext>>();
            services.AddDbContext<OutboxDbContext>(options =>
                options.UseInMemoryDatabase(_dbName).UseInternalServiceProvider(inMemoryServiceProvider));
        });
    }
}
