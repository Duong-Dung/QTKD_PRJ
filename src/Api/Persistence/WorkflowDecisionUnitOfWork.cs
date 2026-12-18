using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Qtkd.BuildingBlocks.Workflow;
using Qtkd.Modules.Contracts.Persistence;
using Qtkd.Modules.Workflow.Persistence;

namespace Qtkd.Api.Persistence;

/// <summary>Shares one physical connection/transaction; TASK-54 keeps ownership of business transitions.</summary>
public sealed class WorkflowDecisionUnitOfWork(WorkflowDbContext workflow, ContractsDbContext contracts) : IWorkflowDecisionUnitOfWork
{
    public async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken ct = default)
    {
        if (workflow.Database.ProviderName == "Microsoft.EntityFrameworkCore.InMemory")
            return await operation(ct); // Test-only provider: no transaction/rollback guarantee.
        if (workflow.Database.ProviderName != "Npgsql.EntityFrameworkCore.PostgreSQL"
            || contracts.Database.ProviderName != "Npgsql.EntityFrameworkCore.PostgreSQL")
            throw new NotSupportedException("Workflow decisions require PostgreSQL.");
        if (workflow.Database.CurrentTransaction != null || contracts.Database.CurrentTransaction != null)
            throw new InvalidOperationException("Workflow decision must own its transaction.");

        // Both modules are registered against the same database at the API composition root.
        contracts.Database.SetDbConnection(workflow.Database.GetDbConnection(), contextOwnsConnection: false);
        await using var transaction = await workflow.Database.BeginTransactionAsync(ct);
        await contracts.Database.UseTransactionAsync(transaction.GetDbTransaction(), ct);
        try
        {
            var result = await operation(ct);
            await transaction.CommitAsync(ct);
            return result;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            workflow.ChangeTracker.Clear();
            contracts.ChangeTracker.Clear();
            throw;
        }
        finally
        {
            await contracts.Database.UseTransactionAsync(null, CancellationToken.None);
        }
    }
}
