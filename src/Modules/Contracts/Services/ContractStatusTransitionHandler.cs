using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Events;
using Qtkd.BuildingBlocks.Scheduling;
using Qtkd.Modules.Contracts.Domain;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Contracts.Persistence;

namespace Qtkd.Modules.Contracts.Services;

/// <summary>
/// TASK-105 &amp; TASK-107: Job nền cập nhật trạng thái Hợp đồng (CTR-05: Approved -> Active -> Expired)
/// và tự động kích hoạt / áp dụng Phụ lục hợp đồng khi đến ngày hiệu lực.
/// </summary>
public sealed class ContractStatusTransitionHandler : IDailyStatusTransitionHandler
{
    private readonly ContractsDbContext _dbContext;
    private readonly IAddendumApplicationService _addendumApplicationService;
    private readonly IDomainEventPublisher _eventPublisher;

    public string JobName => "ContractAndAddendumDailyStatusTransition";

    public ContractStatusTransitionHandler(
        ContractsDbContext dbContext,
        IAddendumApplicationService addendumApplicationService,
        IDomainEventPublisher? eventPublisher = null)
    {
        _dbContext = dbContext;
        _addendumApplicationService = addendumApplicationService;
        _eventPublisher = eventPublisher ?? NoOpDomainEventPublisher.Instance;
    }

    public async Task<int> ExecuteAsync(DateOnly effectiveDate, CancellationToken ct = default)
    {
        var changedCount = 0;
        var now = DateTimeOffset.UtcNow;
        var eventsToPublish = new List<ContractStatusChangedEvent>();

        // 1. CTR-05: Hết hạn hợp đồng Active hoặc Approved có EffectiveTo < effectiveDate
        var toExpire = await _dbContext.Contracts
            .Where(c =>
                (c.Status == ContractStatus.Active || c.Status == ContractStatus.Approved)
                && c.EffectiveTo < effectiveDate)
            .ToListAsync(ct);

        foreach (var contract in toExpire)
        {
            var prev = contract.Status;
            ContractStateMachine.Transition(contract, ContractStatus.Expired);
            contract.UpdatedAt = now;
            changedCount++;
            eventsToPublish.Add(new ContractStatusChangedEvent(
                contract.Id,
                contract.Code,
                prev.ToString(),
                ContractStatus.Expired.ToString(),
                null,
                $"Hết hạn hiệu lực theo ngày {effectiveDate:yyyy-MM-dd} (CTR-05)",
                now));
        }

        // 2. CTR-05: Kích hoạt hợp đồng Approved khi đến ngày hiệu lực (EffectiveFrom <= effectiveDate <= EffectiveTo)
        var toActivate = await _dbContext.Contracts
            .Where(c =>
                c.Status == ContractStatus.Approved
                && c.EffectiveFrom <= effectiveDate
                && c.EffectiveTo >= effectiveDate)
            .ToListAsync(ct);

        foreach (var contract in toActivate)
        {
            var prev = contract.Status;
            ContractStateMachine.Transition(contract, ContractStatus.Active);
            contract.UpdatedAt = now;
            changedCount++;
            eventsToPublish.Add(new ContractStatusChangedEvent(
                contract.Id,
                contract.Code,
                prev.ToString(),
                ContractStatus.Active.ToString(),
                null,
                $"Tự động kích hoạt theo ngày hiệu lực {effectiveDate:yyyy-MM-dd} (CTR-05)",
                now));
        }

        if (changedCount > 0)
        {
            await _dbContext.SaveChangesAsync(ct);
            foreach (var ev in eventsToPublish)
            {
                await _eventPublisher.PublishAsync(ev, ct);
            }
        }

        // 3. TASK-107: Kích hoạt & áp dụng phụ lục đã duyệt đến ngày hiệu lực (theo thứ tự EffectiveFrom, CreatedAt)
        var addendaToApply = await _dbContext.ContractAddenda
            .AsNoTracking()
            .Where(a =>
                !a.IsApplied
                && (a.Status == ContractStatus.Approved || a.Status == ContractStatus.Active)
                && a.EffectiveFrom <= effectiveDate)
            .OrderBy(a => a.EffectiveFrom)
            .ThenBy(a => a.CreatedAt)
            .Select(a => a.Id)
            .ToListAsync(ct);

        foreach (var addendumId in addendaToApply)
        {
            if (await _addendumApplicationService.ApplyIfEffectiveAsync(addendumId, effectiveDate, null, ct))
            {
                changedCount++;
            }
        }

        return changedCount;
    }
}
