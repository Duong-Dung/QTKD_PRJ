using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Contracts;
using Qtkd.Modules.Payments.Entities;
using Qtkd.Modules.Payments.Persistence;

namespace Qtkd.Modules.Payments.Services;

/// <summary>
/// Kiểm tra nhanh kỳ thanh toán đã có bảng thanh toán đang hoạt động hay chưa,
/// tách riêng khỏi <see cref="PaymentStatementService"/> để tránh phụ thuộc vòng (circular DI)
/// với <see cref="IBillingPeriodLookupService"/>.
/// </summary>
public sealed class PaymentPeriodUsageChecker(PaymentsDbContext dbContext) : IPaymentPeriodUsageChecker
{
    public Task<bool> HasActiveStatementForPeriodAsync(Guid periodId, CancellationToken ct = default)
    {
        return dbContext.Statements
            .AsNoTracking()
            .AnyAsync(s => s.PeriodId == periodId && s.Status != PaymentStatementStatus.Cancelled, ct);
    }
}
