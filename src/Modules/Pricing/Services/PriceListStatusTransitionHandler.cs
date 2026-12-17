using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Qtkd.BuildingBlocks.Scheduling;
using Qtkd.Modules.Pricing.Entities;
using Qtkd.Modules.Pricing.Persistence;

namespace Qtkd.Modules.Pricing.Services;

/// <summary>
/// TASK-76: Chuyển trạng thái bảng giá theo ngày hiệu lực.
/// - Approved -> Effective khi ValidFrom &lt;= effectiveDate &lt;= ValidTo (chuyển version cũ cùng group sang Superseded theo PRC-04).
/// - Effective (hoặc Approved đã quá hạn) -> Expired khi ValidTo &lt; effectiveDate.
/// </summary>
public sealed class PriceListStatusTransitionHandler : IDailyStatusTransitionHandler
{
    private readonly PricingDbContext _dbContext;
    private readonly ILogger<PriceListStatusTransitionHandler> _logger;

    public string JobName => "PriceListDailyStatusTransition";

    public PriceListStatusTransitionHandler(
        PricingDbContext dbContext,
        ILogger<PriceListStatusTransitionHandler> logger)
    {
        _dbContext = dbContext;
        _logger = logger;
    }

    public async Task<int> ExecuteAsync(DateOnly effectiveDate, CancellationToken ct = default)
    {
        var changedCount = 0;
        var now = DateTimeOffset.UtcNow;

        // 1. Hết hạn các bảng giá Effective hoặc Approved có ValidTo < effectiveDate
        var toExpire = await _dbContext.PriceLists
            .Where(p =>
                (p.Status == PriceListStatus.Effective || p.Status == PriceListStatus.Approved)
                && p.ValidTo < effectiveDate)
            .ToListAsync(ct);

        foreach (var pl in toExpire)
        {
            pl.Status = PriceListStatus.Expired;
            pl.UpdatedAt = now;
            pl.UpdatedBy = "system-daily-job";
            changedCount++;
        }

        // 2. Kích hoạt các bảng giá Approved đến ngày hiệu lực (ValidFrom <= effectiveDate <= ValidTo)
        var toActivate = await _dbContext.PriceLists
            .Where(p =>
                p.Status == PriceListStatus.Approved
                && p.ValidFrom <= effectiveDate
                && p.ValidTo >= effectiveDate)
            .OrderBy(p => p.Version)
            .ThenBy(p => p.CreatedAt)
            .ToListAsync(ct);

        foreach (var pl in toActivate)
        {
            // PRC-04: Chuyển version cũ cùng nhóm đang Effective sang Superseded
            var groupId = pl.VersionGroupId == Guid.Empty ? pl.Id : pl.VersionGroupId;
            var oldEffectiveInGroup = await _dbContext.PriceLists
                .Where(existing =>
                    existing.Id != pl.Id
                    && existing.Status == PriceListStatus.Effective
                    && (existing.VersionGroupId == groupId || existing.Id == groupId))
                .ToListAsync(ct);

            foreach (var old in oldEffectiveInGroup)
            {
                old.Status = PriceListStatus.Superseded;
                old.UpdatedAt = now;
                old.UpdatedBy = "system-daily-job";
                changedCount++;
            }

            // PRC-03: Kiểm tra không có bảng giá Effective khác cùng hợp đồng + nhóm dịch vụ chồng thời gian
            var hasOverlap = await _dbContext.PriceLists
                .AnyAsync(other =>
                    other.Id != pl.Id
                    && other.ContractId == pl.ContractId
                    && other.ServiceCategory.ToLower() == pl.ServiceCategory.ToLower()
                    && other.Status == PriceListStatus.Effective
                    && other.ValidFrom <= pl.ValidTo
                    && pl.ValidFrom <= other.ValidTo, ct);

            if (hasOverlap)
            {
                _logger.LogWarning(
                    "Bỏ qua kích hoạt bảng giá {PriceListCode} ({PriceListId}) do chồng thời gian hiệu lực với bảng giá Effective khác (PRC-03).",
                    pl.Code,
                    pl.Id);
                continue;
            }

            pl.Status = PriceListStatus.Effective;
            pl.UpdatedAt = now;
            pl.UpdatedBy = "system-daily-job";
            changedCount++;
        }

        if (changedCount > 0)
        {
            await _dbContext.SaveChangesAsync(ct);
        }

        return changedCount;
    }
}
