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
    Guid OwnerUserId,
    Guid? PaymentOwnerUserId = null);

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
    Task MarkPriceListsUsedAsync(IReadOnlyCollection<Guid> priceListIds, CancellationToken ct = default)
        => Task.CompletedTask;
}

public sealed record ProductionBillingRecordDto(
    Guid Id,
    Guid ContractId,
    Guid ServiceCatalogItemId,
    Guid UnitOfMeasureId,
    string ServiceCode,
    string Unit,
    DateOnly OccurredOn,
    decimal Quantity);

/// <summary>
/// Tra cứu bản ghi sản lượng thuộc kỳ đã chốt để tính bảng thanh toán (TASK-88).
/// </summary>
public interface IProductionRecordLookupService
{
    Task<IReadOnlyList<ProductionBillingRecordDto>> GetRecordsForPeriodAsync(
        Guid contractId,
        DateOnly fromDate,
        DateOnly toDate,
        CancellationToken ct = default);
}

public sealed record EffectivePriceItemDto(
    Guid PriceListId,
    string PriceListCode,
    int Version,
    DateOnly ValidFrom,
    DateOnly ValidTo,
    Guid? ServiceCatalogItemId,
    Guid? UnitOfMeasureId,
    string ServiceCode,
    string ServiceName,
    string Unit,
    decimal UnitPrice,
    decimal VatRate);

public sealed record RequiredBillingServiceDto(
    Guid ServiceCatalogItemId,
    string ServiceCode,
    string ServiceName);

/// <summary>
/// Tra cứu đơn giá hiệu lực và dịch vụ bắt buộc để tính bảng thanh toán (TASK-88).
/// </summary>
public interface IPricingBillingLookupService
{
    Task<IReadOnlyList<EffectivePriceItemDto>> GetEffectivePriceItemsAsync(
        Guid contractId,
        DateOnly fromDate,
        DateOnly toDate,
        CancellationToken ct = default);

    Task<IReadOnlyList<RequiredBillingServiceDto>> GetRequiredBillingServicesAsync(CancellationToken ct = default);
}

/// <summary>
/// Đồng bộ trạng thái hồ sơ nghiệp vụ (PaymentStatement, PriceList...) khi quy trình Workflow có kết quả.
/// </summary>
public interface IWorkflowEntityStatusSyncHandler
{
    string EntityType { get; }
    Task SyncOutcomeAsync(Guid entityId, string outcome, Guid actorUserId, string? reason, CancellationToken ct = default);
}

public sealed record AddendumPriceItemChange(
    string ServiceCode,
    string? Unit,
    decimal NewUnitPrice);

/// <summary>
/// Áp dụng thay đổi đơn giá từ Phụ lục hợp đồng (AddendumChangeType.PriceChange) sang module Pricing (TASK-107).
/// </summary>
public interface IPricingAddendumApplier
{
    Task ApplyAddendumPriceChangesAsync(
        Guid contractId,
        string addendumCode,
        DateOnly effectiveFrom,
        DateOnly contractEffectiveTo,
        IReadOnlyList<AddendumPriceItemChange> priceChanges,
        CancellationToken ct = default);
}

public sealed record PaymentSigningInfoDto(
    Guid Id,
    string StatementNumber,
    Guid ContractId,
    Guid CustomerId,
    string Status,
    decimal GrandTotal,
    string DocumentHashPayload);

/// <summary>
/// Tra cứu và đồng bộ kết quả ký điện tử cho Bảng thanh toán giữa module ESign và Payments (TASK-96, TASK-97).
/// </summary>
public interface IPaymentSigningLookupService
{
    Task<PaymentSigningInfoDto?> GetPaymentForSigningAsync(Guid paymentStatementId, CancellationToken ct = default);
    Task MarkSignedAsync(Guid paymentStatementId, DateTimeOffset signedAt, Guid? actorUserId, CancellationToken ct = default);
}
