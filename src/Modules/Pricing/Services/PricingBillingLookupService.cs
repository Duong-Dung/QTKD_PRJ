using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Contracts;
using Qtkd.Modules.Pricing.Entities;
using Qtkd.Modules.Pricing.Persistence;

namespace Qtkd.Modules.Pricing.Services;

public sealed class PricingBillingLookupService : IPricingBillingLookupService
{
    private readonly PricingDbContext _dbContext;

    public PricingBillingLookupService(PricingDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<IReadOnlyList<EffectivePriceItemDto>> GetEffectivePriceItemsAsync(
        Guid contractId,
        DateOnly fromDate,
        DateOnly toDate,
        CancellationToken ct = default)
    {
        var priceLists = await _dbContext.PriceLists
            .AsNoTracking()
            .Include(p => p.Items)
            .Where(p =>
                p.ContractId == contractId
                && p.Status == PriceListStatus.Effective
                && p.ValidFrom <= toDate
                && fromDate <= p.ValidTo)
            .ToListAsync(ct);

        var result = new List<EffectivePriceItemDto>();
        foreach (var pl in priceLists)
        {
            foreach (var item in pl.Items)
            {
                result.Add(new EffectivePriceItemDto(
                    pl.Id,
                    pl.Code,
                    pl.Version,
                    pl.ValidFrom,
                    pl.ValidTo,
                    item.ServiceCatalogItemId,
                    item.UnitOfMeasureId,
                    item.ServiceCode,
                    item.ServiceName,
                    item.Unit,
                    item.UnitPrice,
                    item.VatRate));
            }
        }

        return result;
    }

    public async Task<IReadOnlyList<RequiredBillingServiceDto>> GetRequiredBillingServicesAsync(CancellationToken ct = default)
    {
        return await _dbContext.ServiceCatalogItems
            .AsNoTracking()
            .Where(s => s.IsActive && s.IsRequiredForBilling)
            .OrderBy(s => s.Code)
            .Select(s => new RequiredBillingServiceDto(s.Id, s.Code, s.Name))
            .ToListAsync(ct);
    }
}
