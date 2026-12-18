using Qtkd.BuildingBlocks.Exceptions;

namespace Qtkd.Modules.Production.Services;

public record ProductionLocation(Guid ContractId, DateOnly OccurredOn);

/// <summary>
/// TASK-81/82 integration boundary. Reject closed periods (409) and hold the same lock
/// as period closing until this lease is disposed after SaveChanges. Updates pass both locations.
/// </summary>
public interface IProductionPeriodGuard
{
    Task<IAsyncDisposable> AcquireWritableAsync(IReadOnlyCollection<ProductionLocation> locations,
        CancellationToken ct = default);
}

public sealed class UnavailableProductionPeriodGuard : IProductionPeriodGuard
{
    public Task<IAsyncDisposable> AcquireWritableAsync(IReadOnlyCollection<ProductionLocation> locations,
        CancellationToken ct = default) => throw new ConflictException(
            "PRODUCTION_PERIOD_DEPENDENCY_NOT_READY: TASK-81/82 chưa cung cấp kiểm tra kỳ đã chốt. Chưa thể ghi sản lượng.");
}
