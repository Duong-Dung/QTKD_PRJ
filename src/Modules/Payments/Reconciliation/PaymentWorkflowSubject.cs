using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.BuildingBlocks.Workflow;
using Qtkd.Modules.Payments.Entities;

namespace Qtkd.Modules.Payments.Reconciliation;

public static class PaymentEditGuard
{
    // Call before editing the statement or any of its lines, using the persisted status.
    public static void EnsureEditable(PaymentStatementStatus status)
    {
        if (status is not (PaymentStatementStatus.Draft or PaymentStatementStatus.Calculated or PaymentStatementStatus.Reconciled))
            throw new ConflictException("Không được sửa trực tiếp bảng thanh toán sau khi gửi duyệt (PAY-05).");
    }
}

public sealed class PaymentWorkflowSubject(IPaymentWorkflowStore store) : IWorkflowSubject
{
    public string EntityType => nameof(PaymentStatement);

    internal async Task<PaymentWorkflowState> LoadAsync(Guid id, CancellationToken ct) =>
        await store.FindAsync(id, ct) ?? throw new NotFoundException("Bảng thanh toán", id);

    internal static void RequireConfirmation(PaymentWorkflowState state)
    {
        if (state.Status is PaymentStatementStatus.Draft or PaymentStatementStatus.Calculated
            || state.Confirmation is not { } proof || proof.ReconciledBy == Guid.Empty
            || proof.ReconciledAt == default || string.IsNullOrWhiteSpace(proof.CustomerConfirmationNote))
            throw new UnprocessableEntityException("cần Khai thác đối soát với khách hàng trước");
    }

    public async Task MarkSubmittedAsync(Guid entityId, Guid actorUserId, CancellationToken ct = default)
    {
        var state = await LoadAsync(entityId, ct);
        await MarkSubmittedAsync(state, actorUserId, ct);
    }

    internal async Task MarkSubmittedAsync(PaymentWorkflowState state, Guid actorUserId, CancellationToken ct)
    {
        if (actorUserId == Guid.Empty) throw new UnauthorizedException();
        if (!state.IsAdjustment)
        {
            RequireConfirmation(state);
            if (state.Status != PaymentStatementStatus.Reconciled)
                throw new ConflictException("Chỉ được gửi duyệt bảng thanh toán Reconciled.");
        }
        else if (state.Status is not (PaymentStatementStatus.Draft
            or PaymentStatementStatus.Calculated
            or PaymentStatementStatus.Reconciled
            or PaymentStatementStatus.RevisionRequested))
        {
            throw new ConflictException($"Không thể gửi duyệt hồ sơ điều chỉnh ở trạng thái {state.Status}.");
        }
        await store.SaveAsync(state, PaymentStatementStatus.Submitted, actorUserId, state.Confirmation, ct);
    }

    public async Task ApplyOutcomeAsync(WorkflowOutcomeSyncRequest request, CancellationToken ct = default)
    {
        if (!string.Equals(request.EntityType, EntityType, StringComparison.OrdinalIgnoreCase) || request.ActorUserId == Guid.Empty)
            throw new ValidationAppException("entityType", "Kết quả workflow không hợp lệ cho bảng thanh toán.");
        var next = request.Outcome switch
        {
            "Approved" => PaymentStatementStatus.Approved,
            "Rejected" => PaymentStatementStatus.Rejected,
            "RevisionRequested" => PaymentStatementStatus.RevisionRequested,
            _ => throw new ValidationAppException("outcome", "Kết quả duyệt không hợp lệ.")
        };
        if (next != PaymentStatementStatus.Approved && string.IsNullOrWhiteSpace(request.Reason))
            throw new ValidationAppException("reason", "Bắt buộc nhập lý do.");
        var state = await LoadAsync(request.EntityId, ct);
        if (state.Status != PaymentStatementStatus.Submitted)
            throw new ConflictException("Bảng thanh toán không còn ở trạng thái Submitted.");
        if (!state.IsAdjustment)
        {
            RequireConfirmation(state);
        }
        await store.SaveAsync(state, next, request.ActorUserId, state.Confirmation, ct);
    }
}
