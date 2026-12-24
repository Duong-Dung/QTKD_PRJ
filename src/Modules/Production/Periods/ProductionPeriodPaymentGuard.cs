using Qtkd.BuildingBlocks.Contracts;
using Qtkd.BuildingBlocks.Exceptions;

namespace Qtkd.Modules.Production.Periods;

/// <summary>
/// Real cross-module guard for <see cref="IProductionPeriodPaymentGuard"/> (TASK-82).
/// Prevents unlocking a billing period that already has an active payment statement.
/// </summary>
public sealed class ProductionPeriodPaymentGuard(IPaymentPeriodUsageChecker paymentUsageChecker) : IProductionPeriodPaymentGuard
{
    public async Task EnsureCanUnlockAsync(Guid contractId, Guid periodId, CancellationToken ct = default)
    {
        if (await paymentUsageChecker.HasActiveStatementForPeriodAsync(periodId, ct))
        {
            throw new ConflictException("Không thể mở khóa kỳ đã có bảng thanh toán đang hoạt động.");
        }
    }
}
