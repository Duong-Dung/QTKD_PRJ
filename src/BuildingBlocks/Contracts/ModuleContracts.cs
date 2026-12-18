namespace Qtkd.BuildingBlocks.Contracts;

public sealed record ContractLookupDto(
    Guid Id,
    string Code,
    Guid CustomerId,
    string Title,
    DateOnly EffectiveFrom,
    DateOnly EffectiveTo,
    string Status,
    bool IsApprovedOrActive,
    Guid OwnerUserId);

/// <summary>
/// Tra cứu thông tin hợp đồng từ các module Pricing, Production, Payments mà không tạo tham chiếu vòng.
/// </summary>
public interface IContractLookupService
{
    Task<ContractLookupDto?> GetByIdAsync(Guid contractId, CancellationToken ct = default);
}

public sealed record BillingPeriodLookupDto(
    Guid Id,
    Guid ContractId,
    string PeriodCode,
    string Name,
    DateOnly FromDate,
    DateOnly ToDate,
    bool IsClosed);

/// <summary>
/// Tra cứu kỳ thanh toán giữa Production và Payments.
/// </summary>
public interface IBillingPeriodLookupService
{
    Task<BillingPeriodLookupDto?> GetByIdAsync(Guid periodId, CancellationToken ct = default);
}

/// <summary>
/// Kiểm tra xem kỳ thanh toán có bảng thanh toán đang hoạt động (chưa hủy) hay không trước khi mở khóa.
/// </summary>
public interface IPaymentPeriodUsageChecker
{
    Task<bool> HasActiveStatementForPeriodAsync(Guid periodId, CancellationToken ct = default);
}

/// <summary>
/// Đánh dấu bảng giá đã được sử dụng khi lập bảng thanh toán (PRC-05).
/// </summary>
public interface IPricingUsageTracker
{
    Task MarkContractPriceListsUsedAsync(Guid contractId, DateOnly fromDate, DateOnly toDate, CancellationToken ct = default);
}

/// <summary>
/// Đồng bộ trạng thái hồ sơ nghiệp vụ (PaymentStatement, PriceList...) khi quy trình Workflow có kết quả.
/// </summary>
public interface IWorkflowEntityStatusSyncHandler
{
    string EntityType { get; }
    Task SyncOutcomeAsync(Guid entityId, string outcome, Guid actorUserId, string? reason, CancellationToken ct = default);
}
