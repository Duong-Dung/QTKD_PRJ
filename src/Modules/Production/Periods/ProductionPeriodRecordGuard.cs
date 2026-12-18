using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Production.Services;

namespace Qtkd.Modules.Production.Periods;

public class ProductionPeriodRecordGuard(IProductionPeriodStore store) : IProductionPeriodGuard
{
    public async Task<IAsyncDisposable> AcquireWritableAsync(IReadOnlyCollection<ProductionLocation> locations,
        CancellationToken ct = default)
    {
        if (locations.Count == 0 || locations.Any(x => x.ContractId == Guid.Empty || x.OccurredOn == default))
            throw new ValidationAppException("locations", "Vị trí sản lượng không hợp lệ.");
        var contractIds = locations.Select(x => x.ContractId).Distinct().Order().ToArray();
        var session = await store.AcquireAsync(contractIds, ct);
        try
        {
            foreach (var contractId in contractIds)
            {
                var periods = await session.ListAsync(contractId, ct);
                if (locations.Where(x => x.ContractId == contractId).Any(location => periods.Any(p =>
                    p.Status == ProductionPeriodStatus.Closed && p.From <= location.OccurredOn && location.OccurredOn <= p.To)))
                    throw new ConflictException("PRODUCTION_PERIOD_CLOSED: Không được thêm, sửa hoặc xóa sản lượng trong kỳ đã chốt.");
            }
            return session; // TASK-78 disposes only after its SaveChangesAsync has finished.
        }
        catch
        {
            await session.DisposeAsync();
            throw;
        }
    }
}
