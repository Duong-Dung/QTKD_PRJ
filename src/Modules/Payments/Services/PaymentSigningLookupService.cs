using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Contracts;
using Qtkd.Modules.Payments.Entities;
using Qtkd.Modules.Payments.Persistence;

namespace Qtkd.Modules.Payments.Services;

/// <summary>
/// Cung cấp thông tin Bảng thanh toán cho module ESign và đồng bộ trạng thái Signed (TASK-96, TASK-97).
/// </summary>
public sealed class PaymentSigningLookupService(
    PaymentsDbContext dbContext,
    TimeProvider clock) : IPaymentSigningLookupService
{
    public async Task<PaymentSigningInfoDto?> GetPaymentForSigningAsync(
        Guid paymentStatementId,
        CancellationToken ct = default)
    {
        var statement = await dbContext.Statements
            .AsNoTracking()
            .Include(s => s.Lines)
            .FirstOrDefaultAsync(s => s.Id == paymentStatementId, ct);

        if (statement is null)
        {
            return null;
        }

        var linesDigest = string.Join(
            ";",
            statement.Lines
                .OrderBy(l => l.ServiceCode, StringComparer.OrdinalIgnoreCase)
                .ThenBy(l => l.UnitPrice)
                .Select(l =>
                    $"{l.ServiceCode}:{l.Quantity.ToString(CultureInfo.InvariantCulture)}:{l.UnitPrice.ToString(CultureInfo.InvariantCulture)}:{l.LineTotal.ToString(CultureInfo.InvariantCulture)}"));

        var hashPayload = string.Join(
            "|",
            statement.Id.ToString("N"),
            statement.StatementNumber,
            statement.ContractId.ToString("N"),
            statement.PeriodCode,
            statement.TotalAmount.ToString(CultureInfo.InvariantCulture),
            statement.VatAmount.ToString(CultureInfo.InvariantCulture),
            statement.GrandTotal.ToString(CultureInfo.InvariantCulture),
            linesDigest);

        return new PaymentSigningInfoDto(
            statement.Id,
            statement.StatementNumber,
            statement.ContractId,
            statement.CustomerId,
            statement.Status.ToString(),
            statement.GrandTotal,
            hashPayload);
    }

    public async Task MarkSignedAsync(
        Guid paymentStatementId,
        DateTimeOffset signedAt,
        Guid? actorUserId,
        CancellationToken ct = default)
    {
        var statement = await dbContext.Statements
            .FirstOrDefaultAsync(s => s.Id == paymentStatementId, ct);

        if (statement is null)
        {
            return;
        }

        if (statement.Status == PaymentStatementStatus.Signed)
        {
            return;
        }

        statement.Status = PaymentStatementStatus.Signed;
        statement.UpdatedAt = signedAt == default ? clock.GetUtcNow().ToUniversalTime() : signedAt.ToUniversalTime();
        if (actorUserId.HasValue && actorUserId.Value != Guid.Empty)
        {
            statement.UpdatedBy = actorUserId.Value;
        }

        await dbContext.SaveChangesAsync(ct);
    }
}
