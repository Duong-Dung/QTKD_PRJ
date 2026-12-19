using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Qtkd.BuildingBlocks.Workflow;
using Qtkd.Modules.Contracts.Persistence;
using Qtkd.Modules.Workflow.Persistence;
using Qtkd.Modules.Pricing.Persistence;
using Qtkd.Modules.Payments.Persistence;

namespace Qtkd.Api.Persistence;

/// <summary>Shares one transaction for workflow submission/decisions and the business outcome adapters.</summary>
public sealed class WorkflowDecisionUnitOfWork(WorkflowDbContext workflow, ContractsDbContext contracts,
    PricingDbContext pricing, PaymentsDbContext payments) : IWorkflowDecisionUnitOfWork
{
    public async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken ct = default)
    {
        if (workflow.Database.ProviderName == "Microsoft.EntityFrameworkCore.InMemory")
            return await operation(ct); // Test-only provider: no transaction/rollback guarantee.
        if (workflow.Database.ProviderName != "Npgsql.EntityFrameworkCore.PostgreSQL"
            || contracts.Database.ProviderName != "Npgsql.EntityFrameworkCore.PostgreSQL"
            || pricing.Database.ProviderName != "Npgsql.EntityFrameworkCore.PostgreSQL"
            || payments.Database.ProviderName != "Npgsql.EntityFrameworkCore.PostgreSQL")
            throw new NotSupportedException("Workflow decisions require PostgreSQL.");
        if (workflow.Database.CurrentTransaction != null || contracts.Database.CurrentTransaction != null
            || pricing.Database.CurrentTransaction != null || payments.Database.CurrentTransaction != null)
            throw new InvalidOperationException("Workflow decision must own its transaction.");

        // Participating modules use the same database at the API composition root.
        contracts.Database.SetDbConnection(workflow.Database.GetDbConnection(), contextOwnsConnection: false);
        pricing.Database.SetDbConnection(workflow.Database.GetDbConnection(), contextOwnsConnection: false);
        payments.Database.SetDbConnection(workflow.Database.GetDbConnection(), contextOwnsConnection: false);
        await using var transaction = await workflow.Database.BeginTransactionAsync(ct);
        await contracts.Database.UseTransactionAsync(transaction.GetDbTransaction(), ct);
        await pricing.Database.UseTransactionAsync(transaction.GetDbTransaction(), ct);
        await payments.Database.UseTransactionAsync(transaction.GetDbTransaction(), ct);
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
            pricing.ChangeTracker.Clear();
            payments.ChangeTracker.Clear();
            throw;
        }
        finally
        {
            await contracts.Database.UseTransactionAsync(null, CancellationToken.None);
            await pricing.Database.UseTransactionAsync(null, CancellationToken.None);
            await payments.Database.UseTransactionAsync(null, CancellationToken.None);
        }
    }
}
