using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Payments.Entities;

namespace Qtkd.Modules.Payments.Reconciliation;

public sealed record PaymentConfirmation(Guid ReconciledBy, DateTimeOffset ReconciledAt, string CustomerConfirmationNote);

public sealed record PaymentWorkflowState(Guid Id, PaymentStatementStatus Status, uint RowVersion,
    PaymentConfirmation? Confirmation = null, bool IsAdjustment = false);

/// <summary>
/// Adapter TASK-87/88. Read and write in the caller's workflow transaction. Compare status and
/// RowVersion on write, throw DbUpdateConcurrencyException on stale data. Preserve all amounts/lines.
/// </summary>
public interface IPaymentWorkflowStore
{
    Task<PaymentWorkflowState?> FindAsync(Guid id, CancellationToken ct);
    Task SaveAsync(PaymentWorkflowState original, PaymentStatementStatus next, Guid actorId,
        PaymentConfirmation? confirmation, CancellationToken ct);
}

internal sealed class UnavailablePaymentWorkflowStore : IPaymentWorkflowStore
{
    private static ConflictException Missing() =>
        new("Chưa tích hợp dữ liệu đối soát bảng thanh toán TASK-87/88.");

    public Task<PaymentWorkflowState?> FindAsync(Guid id, CancellationToken ct) => throw Missing();
    public Task SaveAsync(PaymentWorkflowState original, PaymentStatementStatus next, Guid actorId,
        PaymentConfirmation? confirmation, CancellationToken ct) => throw Missing();
}
