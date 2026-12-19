using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Workflow;
using Qtkd.Modules.Payments.Persistence;

namespace Qtkd.Api.Persistence;

/// <summary>TASK-51 composition adapter: resolves document/customer summaries without module dependencies.</summary>
public sealed class WorkflowDocumentSummaryLookup(QtkdDbContext db, PaymentsDbContext? paymentsDb = null) : IWorkflowDocumentSummaryLookup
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
        var payments = references.Where(x => x.EntityType == "PaymentStatement").Select(x => x.EntityId).Distinct().ToArray();
        if (payments.Length > 0 && paymentsDb is not null)
        {
            var stmtList = await paymentsDb.Statements.AsNoTracking()
                .Where(s => payments.Contains(s.Id))
                .Select(s => new { s.Id, s.StatementNumber, s.ContractId, s.CustomerId })
                .ToListAsync(ct);

            var contractIds = stmtList.Select(s => s.ContractId).Distinct().ToArray();
            var contractMap = await db.Contracts.AsNoTracking()
                .Where(c => contractIds.Contains(c.Id))
                .ToDictionaryAsync(c => c.Id, c => c.Code, ct);

            var customerIds = stmtList.Select(s => s.CustomerId).Distinct().ToArray();
            var customerMap = await db.Customers.AsNoTracking()
                .Where(c => customerIds.Contains(c.Id))
                .ToDictionaryAsync(c => c.Id, c => c.Name, ct);

            foreach (var s in stmtList)
            {
                contractMap.TryGetValue(s.ContractId, out var contractCode);
                customerMap.TryGetValue(s.CustomerId, out var customerName);
                result[new("PaymentStatement", s.Id)] = new WorkflowDocumentSummary(
                    "PaymentStatement",
                    s.Id,
                    s.StatementNumber,
                    s.ContractId,
                    contractCode ?? string.Empty,
                    s.CustomerId,
                    customerName);
            }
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
        return result;
    }
}
