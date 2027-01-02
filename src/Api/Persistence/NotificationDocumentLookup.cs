using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Contracts;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Payments.Persistence;

namespace Qtkd.Api.Persistence;

/// <summary>
/// Composition adapter cho module Notification: tra cứu người tạo/phụ trách hồ sơ và danh sách hợp đồng sắp hết hạn
/// mà không tạo tham chiếu chéo trực tiếp giữa các module (TASK-102).
/// </summary>
public sealed class NotificationDocumentLookup(
    QtkdDbContext db,
    PaymentsDbContext? paymentsDb = null) : INotificationDocumentLookup
{
    public async Task<NotificationDocumentContext?> GetDocumentContextAsync(
        string entityType,
        Guid entityId,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(entityType) || entityId == Guid.Empty)
        {
            return null;
        }

        var normalized = entityType.Trim();

        if (string.Equals(normalized, "Contract", StringComparison.OrdinalIgnoreCase))
        {
            var contract = await db.Contracts
                .AsNoTracking()
                .Where(c => c.Id == entityId)
                .Select(c => new
                {
                    c.Id,
                    c.Code,
                    c.Title,
                    c.OwnerUserId,
                    c.PaymentOwnerUserId,
                    c.CreatedBy
                })
                .FirstOrDefaultAsync(ct);

            if (contract is null)
            {
                return null;
            }

            var owners = CollectDistinctUsers(contract.OwnerUserId, contract.CreatedBy);
            var paymentOwners = CollectDistinctUsers(contract.PaymentOwnerUserId, contract.OwnerUserId, contract.CreatedBy);
            return new NotificationDocumentContext(
                "Contract",
                contract.Id,
                contract.Code,
                contract.Title,
                contract.Id,
                owners,
                paymentOwners);
        }

        if (string.Equals(normalized, "Addendum", StringComparison.OrdinalIgnoreCase))
        {
            var addendum = await (
                from a in db.ContractAddenda.AsNoTracking()
                join c in db.Contracts.AsNoTracking() on a.ContractId equals c.Id into contracts
                from c in contracts.DefaultIfEmpty()
                where a.Id == entityId
                select new
                {
                    a.Id,
                    a.Code,
                    a.Description,
                    a.ContractId,
                    a.OwnerUserId,
                    a.CreatedBy,
                    ContractOwnerUserId = c == null ? (Guid?)null : c.OwnerUserId
                }).FirstOrDefaultAsync(ct);

            if (addendum is null)
            {
                return null;
            }

            var owners = CollectDistinctUsers(addendum.OwnerUserId, addendum.CreatedBy, addendum.ContractOwnerUserId);
            return new NotificationDocumentContext(
                "Addendum",
                addendum.Id,
                addendum.Code,
                addendum.Description,
                addendum.ContractId,
                owners,
                owners);
        }

        if (string.Equals(normalized, "PriceList", StringComparison.OrdinalIgnoreCase))
        {
            var priceList = await (
                from p in db.PriceLists.AsNoTracking()
                join c in db.Contracts.AsNoTracking() on p.ContractId equals c.Id into contracts
                from c in contracts.DefaultIfEmpty()
                where p.Id == entityId
                select new
                {
                    p.Id,
                    p.Code,
                    p.Name,
                    p.ContractId,
                    p.CreatedBy,
                    ContractOwnerUserId = c == null ? (Guid?)null : c.OwnerUserId
                }).FirstOrDefaultAsync(ct);

            if (priceList is null)
            {
                return null;
            }

            var owners = CollectDistinctUsers(priceList.CreatedBy, priceList.ContractOwnerUserId);
            return new NotificationDocumentContext(
                "PriceList",
                priceList.Id,
                priceList.Code,
                priceList.Name,
                priceList.ContractId,
                owners,
                owners);
        }

        if (string.Equals(normalized, "PaymentStatement", StringComparison.OrdinalIgnoreCase)
            && paymentsDb is not null)
        {
            var statement = await paymentsDb.Statements
                .AsNoTracking()
                .Where(s => s.Id == entityId)
                .Select(s => new
                {
                    s.Id,
                    s.StatementNumber,
                    s.PeriodName,
                    s.ContractId,
                    s.CreatedBy
                })
                .FirstOrDefaultAsync(ct);

            if (statement is null)
            {
                return null;
            }

            var contract = await db.Contracts
                .AsNoTracking()
                .Where(c => c.Id == statement.ContractId)
                .Select(c => new { c.OwnerUserId, c.PaymentOwnerUserId })
                .FirstOrDefaultAsync(ct);

            var paymentOwners = CollectDistinctUsers(statement.CreatedBy, contract?.PaymentOwnerUserId);
            var owners = CollectDistinctUsers(statement.CreatedBy, contract?.PaymentOwnerUserId, contract?.OwnerUserId);
            if (paymentOwners.Count == 0)
            {
                paymentOwners = owners;
            }

            return new NotificationDocumentContext(
                "PaymentStatement",
                statement.Id,
                statement.StatementNumber,
                statement.PeriodName,
                statement.ContractId,
                owners,
                paymentOwners);
        }

        return null;
    }

    public async Task<IReadOnlyList<ExpiringContractSnapshot>> GetExpiringContractsAsync(
        DateOnly effectiveDate,
        int maxThresholdDays,
        CancellationToken ct = default)
    {
        if (maxThresholdDays < 0)
        {
            return Array.Empty<ExpiringContractSnapshot>();
        }

        var upperBound = effectiveDate.AddDays(maxThresholdDays);

        return await (
            from c in db.Contracts.AsNoTracking()
            join cust in db.Customers.AsNoTracking() on c.CustomerId equals cust.Id into customers
            from cust in customers.DefaultIfEmpty()
            where (c.Status == ContractStatus.Active || c.Status == ContractStatus.Approved)
                  && c.EffectiveTo >= effectiveDate
                  && c.EffectiveTo <= upperBound
            orderby c.EffectiveTo, c.Code
            select new ExpiringContractSnapshot(
                c.Id,
                c.Code,
                c.Title,
                cust == null ? null : cust.Name,
                c.EffectiveTo,
                c.OwnerUserId,
                c.PaymentOwnerUserId,
                c.CreatedBy))
            .ToListAsync(ct);
    }

    private static IReadOnlyList<Guid> CollectDistinctUsers(params Guid?[] candidates)
    {
        var result = new List<Guid>(candidates.Length);
        var seen = new HashSet<Guid>();
        foreach (var candidate in candidates)
        {
            if (candidate.HasValue && candidate.Value != Guid.Empty && seen.Add(candidate.Value))
            {
                result.Add(candidate.Value);
            }
        }

        return result;
    }
}
