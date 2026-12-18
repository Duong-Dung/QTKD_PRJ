using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Workflow;

namespace Qtkd.Api.Persistence;

/// <summary>TASK-51 composition adapter: resolves document/customer summaries without module dependencies.</summary>
public sealed class WorkflowDocumentSummaryLookup(QtkdDbContext db) : IWorkflowDocumentSummaryLookup
{
    public async Task<IReadOnlyDictionary<WorkflowDocumentReference, WorkflowDocumentSummary>> GetSummariesAsync(
        IReadOnlyCollection<WorkflowDocumentReference> references, CancellationToken ct = default)
    {
        var result = new Dictionary<WorkflowDocumentReference, WorkflowDocumentSummary>();
        var contracts = references.Where(x => x.EntityType == "Contract").Select(x => x.EntityId).Distinct().ToArray();
        if (contracts.Length > 0)
        {
            var summaries = await (from contract in db.Contracts.AsNoTracking()
                join customer in db.Customers.AsNoTracking() on contract.CustomerId equals customer.Id into customers
                from customer in customers.DefaultIfEmpty()
                where contracts.Contains(contract.Id)
                select new WorkflowDocumentSummary("Contract", contract.Id, contract.Code, contract.Id, contract.Code,
                    contract.CustomerId, customer == null ? null : customer.Name)).ToListAsync(ct);
            foreach (var summary in summaries) result[new(summary.EntityType, summary.EntityId)] = summary;
        }
        var addenda = references.Where(x => x.EntityType == "Addendum").Select(x => x.EntityId).Distinct().ToArray();
        if (addenda.Length > 0)
        {
            var summaries = await (from addendum in db.ContractAddenda.AsNoTracking()
                join contract in db.Contracts.AsNoTracking() on addendum.ContractId equals contract.Id
                join customer in db.Customers.AsNoTracking() on contract.CustomerId equals customer.Id into customers
                from customer in customers.DefaultIfEmpty()
                where addenda.Contains(addendum.Id)
                select new WorkflowDocumentSummary("Addendum", addendum.Id, addendum.Code, contract.Id, contract.Code,
                    contract.CustomerId, customer == null ? null : customer.Name)).ToListAsync(ct);
            foreach (var summary in summaries) result[new(summary.EntityType, summary.EntityId)] = summary;
        }
        var priceLists = references.Where(x => x.EntityType == "PriceList").Select(x => x.EntityId).Distinct().ToArray();
        if (priceLists.Length > 0)
        {
            var summaries = await (from price in db.PriceLists.AsNoTracking()
                join contract in db.Contracts.AsNoTracking() on price.ContractId equals contract.Id
                join customer in db.Customers.AsNoTracking() on contract.CustomerId equals customer.Id into customers
                from customer in customers.DefaultIfEmpty()
                where priceLists.Contains(price.Id)
                select new WorkflowDocumentSummary("PriceList", price.Id, price.Code, contract.Id, contract.Code,
                    contract.CustomerId, customer == null ? null : customer.Name)).ToListAsync(ct);
            foreach (var summary in summaries) result[new(summary.EntityType, summary.EntityId)] = summary;
        }
        // PaymentStatement still has no migrated adapter. Never borrow another type's metadata.
        return result;
    }
}
