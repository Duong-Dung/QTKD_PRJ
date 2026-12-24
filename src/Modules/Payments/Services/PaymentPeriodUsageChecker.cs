using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Contracts;
using Qtkd.Modules.Payments.Entities;
using Qtkd.Modules.Payments.Persistence;

namespace Qtkd.Modules.Payments.Services;

/// <summary>
/// Standalone lookup for <see cref="IPaymentPeriodUsageChecker"/> to avoid circular DI between Production and Payments.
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
