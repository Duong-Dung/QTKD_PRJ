using Microsoft.AspNetCore.Hosting;
using System.Data.Common;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Qtkd.Api.Persistence;
using Qtkd.BuildingBlocks.Persistence;
using Qtkd.BuildingBlocks.Events;
using Qtkd.Modules.Identity.Persistence;
using Qtkd.Modules.Contracts.Persistence;
using Qtkd.Modules.Customers.Persistence;
using Qtkd.Modules.Workflow.Entities;
using Qtkd.Modules.Workflow.Persistence;

namespace Qtkd.IntegrationTests;

// Opt-in: never points the API at the supplied database. A new, isolated database is created.
public sealed class PostgresWorkflowFactAttribute : FactAttribute
{
    public PostgresWorkflowFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TASK43_POSTGRES_CONNECTION")))
            Skip = "Set TASK43_POSTGRES_CONNECTION to a PostgreSQL admin connection to run real-database tests.";
    }
}

public sealed class WorkflowWriteInterceptor : SaveChangesInterceptor
{
    private sealed class WriteGate(int participants)
    {
        public int Remaining = participants;
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private WriteGate? gate;
    private int failNextInsert;
    private int failNextSubmission;
    private int failNextActivation;
    public void SynchronizeNextWrites(int participants) => gate = new WriteGate(participants);
    public void FailNextDefinitionInsertWithRealForeignKeyViolation() => Interlocked.Exchange(ref failNextInsert, 1);
    public void FailNextSubmissionWithRealForeignKeyViolation() => Interlocked.Exchange(ref failNextSubmission, 1);
    public void FailNextActivationWithRealForeignKeyViolation() => Interlocked.Exchange(ref failNextActivation, 1);

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        var current = gate;
        if (current != null)
        {
            if (Interlocked.Decrement(ref current.Remaining) == 0)
            {
                Interlocked.CompareExchange(ref gate, null, current);
                current.Release.TrySetResult();
            }
            await current.Release.Task.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken);
        }
        var inserted = eventData.Context!.ChangeTracker.Entries<WorkflowDefinition>()
            .FirstOrDefault(x => x.State == EntityState.Added);
        if (inserted != null && Interlocked.Exchange(ref failNextInsert, 0) == 1)
            inserted.Entity.Steps.First().AssigneeUserId = Guid.NewGuid();
        var submission = eventData.Context.ChangeTracker.Entries<WorkflowInstance>().FirstOrDefault(x => x.State == EntityState.Added);
        if (submission != null && Interlocked.Exchange(ref failNextSubmission, 0) == 1)
            submission.Entity.History.First().ActorUserId = Guid.NewGuid();
        var activated = eventData.Context.ChangeTracker.Entries<WorkflowStepInstance>()
            .FirstOrDefault(x => x.State == EntityState.Modified && x.Property(s => s.Status).IsModified && x.Entity.Status == WorkflowStepStatus.Pending);
        if (activated != null && Interlocked.Exchange(ref failNextActivation, 0) == 1)
            activated.Entity.AssigneeUserId = Guid.NewGuid();
        return result;
    }
}

public sealed class PostgresWorkflowFactory(string connectionString) : WebApplicationFactory<Program>
{
    public WorkflowWriteInterceptor Writes { get; } = new();
    public WorkflowReadCounter Reads { get; } = new();
    public WorkflowOutcomeFailureHandler OutcomeFailures { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("ConnectionStrings:DefaultConnection", connectionString);
        builder.UseSetting("Database:MigrateOnStartup", "true");
        builder.UseSetting("Database:SeedOnStartup", "true");
        builder.UseSetting("DailyStatusTransition:Enabled", "false");
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IDomainEventHandler<ContractStatusChangedEvent>>(OutcomeFailures);
            services.AddSingleton<IDomainEventHandler<AddendumStatusChangedEvent>>(OutcomeFailures);
            services.AddDbContext<QtkdDbContext>(options =>
            {
                PostgresDbContextOptions.Configure(options, connectionString, "public");
                options.AddInterceptors(Reads);
            });
            services.AddDbContext<IdentityDbContext>(options =>
            {
                PostgresDbContextOptions.Configure(options, connectionString);
                options.AddInterceptors(Reads);
            });
            services.AddDbContext<ContractsDbContext>(options =>
                PostgresDbContextOptions.Configure(options, connectionString));
            services.AddDbContext<CustomersDbContext>(options =>
                PostgresDbContextOptions.Configure(options, connectionString));
            services.AddDbContext<WorkflowDbContext>(options =>
            {
                PostgresDbContextOptions.Configure(options, connectionString, "public");
                options.AddInterceptors(Writes, Reads);
            });
        });
    }
}

// Injects a failure after TASK-54 SaveChanges, proving the outer transaction rolls back both modules.
public sealed class WorkflowOutcomeFailureHandler : IDomainEventHandler<ContractStatusChangedEvent>, IDomainEventHandler<AddendumStatusChangedEvent>
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, byte> failures = new();
    public void FailOnce(Guid entityId) => failures[entityId] = 0;
    private Task Check(Guid entityId)
    {
        if (failures.TryRemove(entityId, out _)) throw new InvalidOperationException("Injected TASK-54 outcome failure after SaveChanges.");
        return Task.CompletedTask;
    }
    public Task HandleAsync(ContractStatusChangedEvent domainEvent, CancellationToken ct = default) => Check(domainEvent.ContractId);
    public Task HandleAsync(AddendumStatusChangedEvent domainEvent, CancellationToken ct = default) => Check(domainEvent.AddendumId);
}

public sealed class WorkflowReadCounter : DbCommandInterceptor
{
    private int count;
    public int Count => Volatile.Read(ref count);
    public void Reset() => Interlocked.Exchange(ref count, 0);
    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
        CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref count);
        return ValueTask.FromResult(result);
    }
}

public sealed class PostgresWorkflowFixture : IAsyncLifetime
{
    public PostgresWorkflowFactory Factory { get; private set; } = null!;
    public string ConnectionString { get; private set; } = "";
    private string adminConnection = "";
    private readonly string databaseName = "qtkd_task43_test_" + Guid.NewGuid().ToString("N");

    public async Task InitializeAsync()
    {
        var supplied = Environment.GetEnvironmentVariable("TASK43_POSTGRES_CONNECTION");
        if (string.IsNullOrWhiteSpace(supplied)) return;
        var connection = new NpgsqlConnectionStringBuilder(supplied) { Database = "postgres", Pooling = false };
        adminConnection = connection.ConnectionString;
        await using var admin = new NpgsqlConnection(adminConnection);
        await admin.OpenAsync();
        await using var command = new NpgsqlCommand($"CREATE DATABASE \"{databaseName}\"", admin);
        await command.ExecuteNonQueryAsync();
        connection.Database = databaseName;
        ConnectionString = connection.ConnectionString;
        Factory = new PostgresWorkflowFactory(ConnectionString);
    }

    public async Task DisposeAsync()
    {
        if (Factory != null) await Factory.DisposeAsync();
        if (adminConnection.Length == 0) return;
        // Only the random database created by this fixture can be removed.
        if (!databaseName.StartsWith("qtkd_task43_test_", StringComparison.Ordinal)) throw new InvalidOperationException();
        await using var admin = new NpgsqlConnection(adminConnection);
        await admin.OpenAsync();
        await using var command = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{databaseName}\" WITH (FORCE)", admin);
        await command.ExecuteNonQueryAsync();
    }
}
