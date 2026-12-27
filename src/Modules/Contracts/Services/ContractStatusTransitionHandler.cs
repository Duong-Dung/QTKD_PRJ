using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Qtkd.BuildingBlocks.Scheduling;
using Qtkd.Modules.Contracts.Domain;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Contracts.Persistence;

namespace Qtkd.Modules.Contracts.Services;

/// <summary>
/// Tự động chuyển trạng thái hợp đồng theo ngày hiệu lực:
/// - Approved -> Active khi EffectiveFrom &lt;= effectiveDate &lt;= EffectiveTo
/// - Active -> Expired khi EffectiveTo &lt; effectiveDate
/// </summary>
public sealed class ContractStatusTransitionHandler : IDailyStatusTransitionHandler
{
    private readonly ContractsDbContext _dbContext;
    private readonly ILogger<ContractStatusTransitionHandler> _logger;

    public string JobName => "ContractDailyStatusTransition";

    public ContractStatusTransitionHandler(
        ContractsDbContext dbContext,
        ILogger<ContractStatusTransitionHandler> logger)
    {
        _dbContext = dbContext;
        _logger = logger;
    }

    public async Task<int> ExecuteAsync(DateOnly effectiveDate, CancellationToken ct = default)
    {
        var changedCount = 0;
        var now = DateTimeOffset.UtcNow;

        // 1. Kích hoạt các hợp đồng Approved đã đến ngày hiệu lực
        var toActivate = await _dbContext.Contracts
            .Where(c =>
                c.Status == ContractStatus.Approved
                && c.EffectiveFrom <= effectiveDate
                && c.EffectiveTo >= effectiveDate)
            .ToListAsync(ct);

        foreach (var contract in toActivate)
        {
            ContractStateMachine.Transition(contract, ContractStatus.Active);
            contract.UpdatedAt = now;
            contract.UpdatedBy = null;
            changedCount++;
        }

        // 2. Chuyển sang Expired các hợp đồng Active đã quá ngày hết hiệu lực
        var toExpire = await _dbContext.Contracts
            .Where(c =>
                c.Status == ContractStatus.Active
                && c.EffectiveTo < effectiveDate)
            .ToListAsync(ct);

        foreach (var contract in toExpire)
        {
            ContractStateMachine.Transition(contract, ContractStatus.Expired);
            contract.UpdatedAt = now;
            contract.UpdatedBy = null;
            changedCount++;
        }

        if (changedCount > 0)
        {
            await _dbContext.SaveChangesAsync(ct);
            _logger.LogInformation(
                "Đã tự động chuyển trạng thái {Count} hợp đồng cho ngày {EffectiveDate} (Kích hoạt: {Activated}, Hết hạn: {Expired}).",
                changedCount,
                effectiveDate,
                toActivate.Count,
                toExpire.Count);
        }

        return changedCount;
    }
}
