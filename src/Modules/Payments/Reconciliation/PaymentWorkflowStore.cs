using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Payments.Entities;
using Qtkd.Modules.Payments.Persistence;

namespace Qtkd.Modules.Payments.Reconciliation;

/// <summary>
/// Real EF Core / PostgreSQL adapter for <see cref="IPaymentWorkflowStore"/> (TASK-91).
/// Persists reconciliation proof and workflow status transitions on payments.payment_statements.
/// </summary>
public sealed class PaymentWorkflowStore(PaymentsDbContext paymentsDb) : IPaymentWorkflowStore
{
    public async Task<PaymentWorkflowState?> FindAsync(Guid id, CancellationToken ct)
    {
        var statement = await paymentsDb.Statements
            .AsNoTracking()
            .SingleOrDefaultAsync(s => s.Id == id, ct);

        if (statement is null)
        {
            return null;
        }

        PaymentConfirmation? confirmation =
            statement.ReconciledByUserId is { } reconciledBy && reconciledBy != Guid.Empty
            && statement.ReconciledAt is { } reconciledAt
            && !string.IsNullOrWhiteSpace(statement.CustomerConfirmationNote)
                ? new PaymentConfirmation(reconciledBy, reconciledAt, statement.CustomerConfirmationNote)
                : null;

        return new PaymentWorkflowState(statement.Id, statement.Status, statement.RowVersion, confirmation);
    }

    public async Task SaveAsync(
        PaymentWorkflowState original,
        PaymentStatementStatus next,
        Guid actorId,
        PaymentConfirmation? confirmation,
        CancellationToken ct)
    {
        var statement = await paymentsDb.Statements
            .SingleOrDefaultAsync(s => s.Id == original.Id, ct)
            ?? throw new NotFoundException("Bảng thanh toán", original.Id);

        if (statement.Status != original.Status)
        {
            throw new DbUpdateConcurrencyException("Trạng thái bảng thanh toán đã thay đổi bởi yêu cầu khác.");
        }

        var isPostgres = paymentsDb.Database.ProviderName == "Npgsql.EntityFrameworkCore.PostgreSQL";
        if (isPostgres && original.RowVersion != 0)
        {
            paymentsDb.Entry(statement).Property(x => x.RowVersion).OriginalValue = original.RowVersion;
        }

        statement.Status = next;
        statement.UpdatedBy = actorId == Guid.Empty ? null : actorId;
        statement.UpdatedAt = DateTimeOffset.UtcNow;

        if (confirmation is not null)
        {
            if (statement.ReconciledByUserId != confirmation.ReconciledBy || string.IsNullOrWhiteSpace(statement.ReconciledByName))
            {
                statement.ReconciledByName ??= confirmation.ReconciledBy.ToString();
            }
            statement.ReconciledByUserId = confirmation.ReconciledBy;
            statement.ReconciledAt = confirmation.ReconciledAt;
            statement.CustomerConfirmationNote = confirmation.CustomerConfirmationNote;
        }

        await paymentsDb.SaveChangesAsync(ct);
    }
}
