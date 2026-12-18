using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Audit.Entities;

namespace Qtkd.Modules.Contracts.Accountants;

// Application data only. TASK-84 owns the Contract property, column, index and migration.
public record ContractAccountantSnapshot(Guid ContractId, Guid? PaymentOwnerUserId,
    Guid? AssignedBy = null, DateTimeOffset? AssignedAt = null);

/// <summary>
/// Adapter must hold a cross-process contract lock until disposal. Use the same lock protocol
/// for reassignment and payment statement creation, including the latter's SaveChanges.
/// </summary>
public interface IContractAccountantStore
{
    Task<IContractAccountantSession> AcquireAsync(Guid contractId, CancellationToken ct = default);
}

public interface IContractAccountantSession : IAsyncDisposable
{
    Task<ContractAccountantSnapshot> ReadAsync(CancellationToken ct = default);

    /// <summary>
    /// Atomically update TASK-84's owner field plus Contract.UpdatedBy/UpdatedAt and append AuditLog.
    /// Check expectedContractVersion (xmin); map stale updates to 409. Audit failure must roll back ownership.
    /// </summary>
    Task SaveAsync(ContractAccountantSnapshot assignment, uint expectedContractVersion,
        AuditLog audit, CancellationToken ct = default);
}

/// <summary>
/// TASK-88 calls this before creating a statement and keeps the lease until its write commits.
/// No assignment or unavailable persistence must never be treated as authorization.
/// </summary>
public interface IContractPaymentOwnerGuard
{
    Task<IAsyncDisposable> AcquireForStatementAsync(Guid contractId, Guid actorId, CancellationToken ct = default);
}

public sealed class UnavailableContractAccountantStore : IContractAccountantStore
{
    public Task<IContractAccountantSession> AcquireAsync(Guid contractId, CancellationToken ct = default) =>
        throw new ConflictException("CONTRACT_ACCOUNTANT_DEPENDENCY_NOT_READY: Chờ TASK-84 và adapter lưu người phụ trách cùng audit.");
}
