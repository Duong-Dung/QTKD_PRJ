using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Contracts;
using Qtkd.BuildingBlocks.Events;
using Qtkd.Modules.Contracts.Domain;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Contracts.Persistence;

namespace Qtkd.Modules.Contracts.Services;

public interface IAddendumApplicationService
{
    Task<bool> ApplyIfEffectiveAsync(
        Guid addendumId,
        DateOnly effectiveDate,
        Guid? actorUserId = null,
        CancellationToken ct = default);
}

public sealed class AddendumApplicationService : IAddendumApplicationService
{
    private readonly ContractsDbContext _dbContext;
    private readonly IDomainEventPublisher _eventPublisher;
    private readonly IPricingAddendumApplier? _pricingApplier;

    public AddendumApplicationService(
        ContractsDbContext dbContext,
        IDomainEventPublisher? eventPublisher = null,
        IPricingAddendumApplier? pricingApplier = null)
    {
        _dbContext = dbContext;
        _eventPublisher = eventPublisher ?? NoOpDomainEventPublisher.Instance;
        _pricingApplier = pricingApplier;
    }

    public async Task<bool> ApplyIfEffectiveAsync(
        Guid addendumId,
        DateOnly effectiveDate,
        Guid? actorUserId = null,
        CancellationToken ct = default)
    {
        var addendum = await _dbContext.ContractAddenda
            .Include(a => a.PriceItems)
            .FirstOrDefaultAsync(a => a.Id == addendumId, ct);

        if (addendum is null
            || addendum.IsApplied
            || addendum.EffectiveFrom > effectiveDate
            || addendum.Status is not (ContractStatus.Approved or ContractStatus.Active))
        {
            return false;
        }

        var contract = await _dbContext.Contracts
            .FirstOrDefaultAsync(c => c.Id == addendum.ContractId, ct);

        if (contract is null || contract.Status is ContractStatus.Cancelled or ContractStatus.Rejected)
        {
            return false;
        }

        var now = DateTimeOffset.UtcNow;
        var previousAddendumStatus = addendum.Status;
        if (addendum.Status == ContractStatus.Approved)
        {
            ContractStateMachine.Transition(addendum, ContractStatus.Active);
        }

        switch (addendum.ChangeType)
        {
            case AddendumChangeType.ExtendTerm when addendum.NewEffectiveTo.HasValue:
                if (addendum.NewEffectiveTo.Value > contract.EffectiveTo)
                {
                    var prevContractStatus = contract.Status;
                    contract.EffectiveTo = addendum.NewEffectiveTo.Value;
                    contract.ExtendedReason = $"Gia hạn theo phụ lục {addendum.Code}";
                    contract.ExtendedAt = now;
                    if (contract.Status == ContractStatus.Expired && contract.EffectiveTo >= effectiveDate)
                    {
                        ContractStateMachine.Transition(contract, ContractStatus.Active);
                        await _eventPublisher.PublishAsync(
                            new ContractStatusChangedEvent(
                                contract.Id,
                                contract.Code,
                                prevContractStatus.ToString(),
                                contract.Status.ToString(),
                                actorUserId,
                                $"Kích hoạt lại theo phụ lục {addendum.Code}",
                                now),
                            ct);
                    }
                }
                break;

            case AddendumChangeType.PaymentTerms when !string.IsNullOrWhiteSpace(addendum.NewPaymentTerms):
                contract.PaymentTerms = addendum.NewPaymentTerms.Trim();
                break;

            case AddendumChangeType.AddService when !string.IsNullOrWhiteSpace(addendum.Description):
                var marker = $"[{addendum.Code}]";
                if (string.IsNullOrWhiteSpace(contract.ServiceTerms)
                    || !contract.ServiceTerms.Contains(marker, StringComparison.OrdinalIgnoreCase))
                {
                    var line = $"{marker} {addendum.Description.Trim()}";
                    contract.ServiceTerms = string.IsNullOrWhiteSpace(contract.ServiceTerms)
                        ? line
                        : $"{contract.ServiceTerms}\n{line}";
                }
                break;

            case AddendumChangeType.PriceChange when addendum.PriceItems.Count > 0 && _pricingApplier is not null:
                var priceChanges = addendum.PriceItems
                    .Select(p => new AddendumPriceItemChange(p.ServiceCode, p.Unit, p.NewUnitPrice))
                    .ToList();
                await _pricingApplier.ApplyAddendumPriceChangesAsync(
                    contract.Id,
                    addendum.Code,
                    addendum.EffectiveFrom,
                    contract.EffectiveTo,
                    priceChanges,
                    ct);
                break;
        }

        addendum.IsApplied = true;
        addendum.AppliedAt = now;
        addendum.UpdatedAt = now;
        addendum.UpdatedBy = actorUserId;
        contract.UpdatedAt = now;
        contract.UpdatedBy = actorUserId;

        await _dbContext.SaveChangesAsync(ct);

        if (previousAddendumStatus != addendum.Status)
        {
            await _eventPublisher.PublishAsync(
                new AddendumStatusChangedEvent(
                    addendum.Id,
                    addendum.ContractId,
                    addendum.Code,
                    previousAddendumStatus.ToString(),
                    addendum.Status.ToString(),
                    actorUserId,
                    $"Áp dụng phụ lục {addendum.Code} từ ngày {addendum.EffectiveFrom:yyyy-MM-dd}",
                    now),
                ct);
        }

        return true;
    }
}
