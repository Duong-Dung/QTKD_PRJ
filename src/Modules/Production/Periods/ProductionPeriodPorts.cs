using Qtkd.BuildingBlocks.Exceptions;

namespace Qtkd.Modules.Production.Periods;

// Application snapshots, deliberately not EF entities: TASK-81 owns the persistence schema.
public enum ProductionPeriodStatus { Open, Closed }

public record ProductionPeriodSnapshot(Guid Id, Guid ContractId, DateOnly From, DateOnly To,
    ProductionPeriodStatus Status, Guid CreatedBy, DateTimeOffset CreatedAt,
    Guid? ClosedBy = null, DateTimeOffset? ClosedAt = null,
    Guid? UpdatedBy = null, DateTimeOffset? UpdatedAt = null);

public record ProductionPeriodAudit(string Action, Guid ActorId, DateTimeOffset OccurredAt,
    string? Reason, ProductionPeriodSnapshot? Before, ProductionPeriodSnapshot After);

/// <summary>
/// TASK-81 adapter must acquire cross-process exclusive locks for ALL supplied contracts in stable order.
/// The same lock protocol must be used by record writes, period changes and payment statement creation.
/// Locks survive until session disposal, including across ProductionDbContext.SaveChangesAsync (TASK-78).
/// Never register an in-memory adapter in the application runtime.
/// </summary>
public interface IProductionPeriodStore
{
    Task<IProductionPeriodSession> AcquireAsync(IReadOnlyCollection<Guid> contractIds, CancellationToken ct = default);
}

public interface IProductionPeriodSession : IAsyncDisposable
{
    Task<IReadOnlyList<ProductionPeriodSnapshot>> ListAsync(Guid contractId, CancellationToken ct = default);

    /// <summary>
    /// Atomically persist the state AND audit. An audit failure must roll back the transition.
    /// Map exclusion/concurrency conflicts to ConflictException; enforce TASK-81's overlap constraint in PostgreSQL.
    /// </summary>
    Task SaveAsync(ProductionPeriodSnapshot period, ProductionPeriodAudit audit, CancellationToken ct = default);
}

/// <summary>
/// Called while the contract lease is held. The payment module must use the same lock protocol
/// for statement creation/cancellation. Unknown availability must fail closed, never mean "no active statement".
/// </summary>
public interface IProductionPeriodPaymentGuard
{
    Task EnsureCanUnlockAsync(Guid contractId, Guid periodId, CancellationToken ct = default);
}

public sealed class UnavailableProductionPeriodStore : IProductionPeriodStore
{
    public Task<IProductionPeriodSession> AcquireAsync(IReadOnlyCollection<Guid> contractIds, CancellationToken ct = default)
        => throw new ConflictException("PRODUCTION_PERIOD_DEPENDENCY_NOT_READY: Chờ adapter schema kỳ và nhật ký TASK-81.");
}

public sealed class UnavailableProductionPeriodPaymentGuard : IProductionPeriodPaymentGuard
{
    public Task EnsureCanUnlockAsync(Guid contractId, Guid periodId, CancellationToken ct = default)
        => throw new ConflictException("PRODUCTION_PAYMENT_DEPENDENCY_NOT_READY: Chưa thể xác định bảng thanh toán đang hoạt động của kỳ.");
}
