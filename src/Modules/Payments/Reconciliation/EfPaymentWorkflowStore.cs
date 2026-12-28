using Microsoft.EntityFrameworkCore;
using Qtkd.Modules.Payments.Entities;
using Qtkd.Modules.Payments.Persistence;

namespace Qtkd.Modules.Payments.Reconciliation;

/// <summary>
/// Adapter lưu trữ thật trên PostgreSQL cho TASK-91 (đối soát và gửi duyệt bảng thanh toán qua Workflow).
/// - Đọc/ghi trực tiếp trên payments.payment_statements.
/// - Kiểm tra trạng thái và optimistic concurrency (RowVersion / xmin); bảo toàn nguyên vẹn toàn bộ số tiền và các dòng giá.
/// </summary>
public sealed class EfPaymentWorkflowStore(
    PaymentsDbContext dbContext,
    TimeProvider clock) : IPaymentWorkflowStore
{
    public async Task<PaymentWorkflowState?> FindAsync(Guid id, CancellationToken ct)
    {
        var statement = await dbContext.Statements
            .AsNoTracking()
            .SingleOrDefaultAsync(s => s.Id == id, ct);

        if (statement is null)
        {
            return null;
        }

        PaymentConfirmation? confirmation = null;
        if (statement.ReconciledByUserId.HasValue
            && statement.ReconciledByUserId.Value != Guid.Empty
            && statement.ReconciledAt.HasValue
            && !string.IsNullOrWhiteSpace(statement.CustomerConfirmationNote))
        {
            confirmation = new PaymentConfirmation(
                statement.ReconciledByUserId.Value,
                statement.ReconciledAt.Value,
                statement.CustomerConfirmationNote);
        }

        return new PaymentWorkflowState(
            statement.Id,
            statement.Status,
            statement.RowVersion,
            confirmation,
            statement.IsAdjustment);
    }

    public async Task SaveAsync(
        PaymentWorkflowState original,
        PaymentStatementStatus next,
        Guid actorId,
        PaymentConfirmation? confirmation,
        CancellationToken ct)
    {
        var entity = await dbContext.Statements
            .SingleOrDefaultAsync(s => s.Id == original.Id, ct)
            ?? throw new DbUpdateConcurrencyException($"Không tìm thấy bảng thanh toán {original.Id}.");

        if (entity.Status != original.Status || entity.RowVersion != original.RowVersion)
        {
            throw new DbUpdateConcurrencyException(
                $"Bảng thanh toán {original.Id} đã bị thay đổi bởi yêu cầu khác (Status: {entity.Status}, RowVersion: {entity.RowVersion}).");
        }

        dbContext.Entry(entity).Property(e => e.RowVersion).OriginalValue = original.RowVersion;

        entity.Status = next;
        if (confirmation is not null)
        {
            entity.ReconciledByUserId = confirmation.ReconciledBy;
            entity.ReconciledAt = confirmation.ReconciledAt.ToUniversalTime();
            entity.CustomerConfirmationNote = confirmation.CustomerConfirmationNote;
            if (string.IsNullOrWhiteSpace(entity.ReconciledByName))
            {
                entity.ReconciledByName = confirmation.ReconciledBy.ToString();
            }
        }

        entity.UpdatedBy = actorId == Guid.Empty ? null : actorId;
        entity.UpdatedAt = clock.GetUtcNow().ToUniversalTime();

        await dbContext.SaveChangesAsync(ct);
    }
}
