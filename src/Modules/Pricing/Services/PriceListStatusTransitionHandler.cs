using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Qtkd.BuildingBlocks.Scheduling;
using Qtkd.Modules.Pricing.Entities;
using Qtkd.Modules.Pricing.Persistence;

namespace Qtkd.Modules.Pricing.Services;

/// <summary>
/// TASK-76: Chuyển trạng thái bảng giá theo ngày hiệu lực.
/// - Approved -> Effective khi ValidFrom &lt;= effectiveDate &lt;= ValidTo (chuyển version cũ cùng chuỗi sang Superseded theo PRC-04).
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
            pl.UpdatedBy = null;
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
            var contractLists = await _dbContext.PriceLists
                .Where(x => x.ContractId == pl.ContractId)
                .ToListAsync(ct);

            // PRC-04: Tìm các phiên bản cùng chuỗi (tổ tiên / cùng Code) đang Effective để chuyển Superseded
            var chainIds = CollectChainIds(contractLists, pl);
            var oldEffectiveInChain = contractLists
                .Where(existing =>
                    existing.Id != pl.Id
                    && existing.Status == PriceListStatus.Effective
                    && (chainIds.Contains(existing.Id) || string.Equals(existing.Code, pl.Code, StringComparison.OrdinalIgnoreCase)))
                .ToList();

            // PRC-03: Kiểm tra không có bảng giá Effective khác cùng hợp đồng + nhóm dịch vụ chồng thời gian
            var hasOverlap = contractLists.Any(other =>
                other.Id != pl.Id
                && other.Status == PriceListStatus.Effective
                && !chainIds.Contains(other.Id)
                && !string.Equals(other.Code, pl.Code, StringComparison.OrdinalIgnoreCase)
                && ((pl.ServiceCategoryId.HasValue && other.ServiceCategoryId.HasValue && pl.ServiceCategoryId == other.ServiceCategoryId)
                    || string.Equals(other.ServiceCategory.Trim(), pl.ServiceCategory.Trim(), StringComparison.OrdinalIgnoreCase))
                && other.ValidFrom <= pl.ValidTo
                && pl.ValidFrom <= other.ValidTo);

            if (hasOverlap)
            {
                _logger.LogWarning(
                    "Bỏ qua kích hoạt bảng giá {PriceListCode} ({PriceListId}) do chồng thời gian hiệu lực với bảng giá Effective khác (PRC-03).",
                    pl.Code,
                    pl.Id);
                continue;
            }

            // PRC-04: Chỉ supersede phiên bản cũ sau khi phiên bản mới đã qua kiểm tra overlap.
            foreach (var old in oldEffectiveInChain)
            {
                old.Status = PriceListStatus.Superseded;
                old.UpdatedAt = now;
                old.UpdatedBy = null;
                changedCount++;
            }

            pl.Status = PriceListStatus.Effective;
            pl.UpdatedAt = now;
            pl.UpdatedBy = null;
            changedCount++;
        }

        if (changedCount > 0)
        {
            await _dbContext.SaveChangesAsync(ct);
        }

        return changedCount;
    }

    private static HashSet<Guid> CollectChainIds(List<PriceList> contractLists, PriceList target)
    {
        var byId = contractLists.ToDictionary(x => x.Id);
        var root = target;
        var guard = 0;
        while (root.PreviousVersionId.HasValue && byId.TryGetValue(root.PreviousVersionId.Value, out var parent) && guard++ < 100)
        {
            root = parent;
        }

        var childrenByParent = contractLists
            .Where(x => x.PreviousVersionId.HasValue)
            .GroupBy(x => x.PreviousVersionId!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());

        var result = new HashSet<Guid>();
        var queue = new Queue<PriceList>();
        queue.Enqueue(root);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!result.Add(current.Id)) continue;
            if (childrenByParent.TryGetValue(current.Id, out var kids))
            {
                foreach (var kid in kids) queue.Enqueue(kid);
            }
        }

        return result;
    }
}
