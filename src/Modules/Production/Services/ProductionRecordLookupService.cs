using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Contracts;
using Qtkd.Modules.Production.Persistence;

namespace Qtkd.Modules.Production.Services;

public sealed class ProductionRecordLookupService : IProductionRecordLookupService
{
    private readonly ProductionDbContext _dbContext;

    public ProductionRecordLookupService(ProductionDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<IReadOnlyList<ProductionBillingRecordDto>> GetRecordsForPeriodAsync(
        Guid contractId,
        DateOnly fromDate,
        DateOnly toDate,
        CancellationToken ct = default)
    {
        return await _dbContext.Records
            .AsNoTracking()
            .Where(r =>
                r.ContractId == contractId
                && r.OccurredOn >= fromDate
                && r.OccurredOn <= toDate)
            .OrderBy(r => r.OccurredOn)
            .ThenBy(r => r.Id)
            .Select(r => new ProductionBillingRecordDto(
                r.Id,
                r.ContractId,
                r.ServiceCatalogItemId,
                r.UnitOfMeasureId,
                r.ServiceCode,
                r.Unit,
                r.OccurredOn,
                r.Quantity))
            .ToListAsync(ct);
    }
}
