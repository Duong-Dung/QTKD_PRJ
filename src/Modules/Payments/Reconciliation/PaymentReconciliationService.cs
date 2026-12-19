using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.BuildingBlocks.Workflow;
using Qtkd.Modules.Identity.Persistence;
using Qtkd.Modules.Payments.Entities;

namespace Qtkd.Modules.Payments.Reconciliation;

public sealed class PaymentReconciliationService(IdentityDbContext identity, IPaymentWorkflowStore store,
    PaymentWorkflowSubject subject, IWorkflowSubmissionClient workflow, IWorkflowDecisionUnitOfWork unitOfWork,
    TimeProvider clock)
{
    private async Task AuthorizeAsync(Guid actor, Guid id, string department, string permission, CancellationToken ct)
    {
        if (actor == Guid.Empty) throw new UnauthorizedException();
        if (id == Guid.Empty) throw new ValidationAppException("id", "Phải chọn bảng thanh toán.");
        if (!await identity.Users.AnyAsync(u => u.Id == actor && u.IsActive && u.Department != null
            && u.Department.IsActive && u.Department.Code == department
            && u.UserRoles.Any(ur => ur.Role!.RolePermissions.Any(rp => rp.Permission!.Code == permission)), ct))
            throw new ForbiddenException($"Cần quyền {permission} và thuộc phòng {department}.");
    }

    private async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken ct)
    {
        try { return await unitOfWork.ExecuteAsync(action, ct); }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("Bảng thanh toán đã thay đổi. Vui lòng tải lại.");
        }
    }

    public async Task<PaymentConfirmation> ReconcileAsync(Guid actor, Guid id, string? note, CancellationToken ct = default)
    {
        await AuthorizeAsync(actor, id, "KT", "payment.reconcile", ct);
        note = note?.Trim();
        if (string.IsNullOrEmpty(note) || note.Length > 1000)
            throw new ValidationAppException("customerConfirmationNote", "Ghi chú xác nhận của khách hàng phải có từ 1 đến 1000 ký tự.");
        return await ExecuteAsync(async token =>
        {
            var state = await subject.LoadAsync(id, token);
            PaymentEditGuard.EnsureEditable(state.Status);
            if (state.Status != PaymentStatementStatus.Calculated)
                throw new ConflictException("Chỉ đối soát bảng thanh toán Calculated.");
            var proof = new PaymentConfirmation(actor, clock.GetUtcNow(), note);
            await store.SaveAsync(state, PaymentStatementStatus.Reconciled, actor, proof, token);
            return proof;
        }, ct);
    }

    public async Task<WorkflowSubmissionResult> SubmitAsync(Guid actor, Guid id, string? key, string? comment,
        CancellationToken ct = default)
    {
        await AuthorizeAsync(actor, id, "TCKT", "payment.manage", ct);
        return await ExecuteAsync(async token =>
        {
            var state = await subject.LoadAsync(id, token);
            if (state.Status != PaymentStatementStatus.Reconciled && !string.IsNullOrWhiteSpace(key))
            {
                var replay = await workflow.FindByIdempotencyKeyAsync(actor, key, subject.EntityType, id, token);
                if (replay != null) return replay;
            }
            PaymentEditGuard.EnsureEditable(state.Status);
            PaymentWorkflowSubject.RequireConfirmation(state);
            var result = await workflow.SubmitAsync(new(subject.EntityType, id, actor, key, comment), token);
            if (!result.IsIdempotentReplay) await subject.MarkSubmittedAsync(state, actor, token);
            return result;
        }, ct);
    }
}
