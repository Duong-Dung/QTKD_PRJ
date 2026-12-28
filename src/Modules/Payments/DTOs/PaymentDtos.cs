using Qtkd.Modules.Payments.Entities;

namespace Qtkd.Modules.Payments.DTOs;

public sealed record CreatePaymentLineRequest(
    string ServiceCode,
    string ServiceName,
    string Unit,
    decimal UnitPrice,
    decimal Quantity);

public sealed record CreatePaymentStatementRequest(
    Guid ContractId,
    Guid PeriodId,
    IReadOnlyList<CreatePaymentLineRequest>? Lines = null);

public sealed record ReconcilePaymentStatementRequest(string ConfirmationNote);

public sealed record CancelPaymentStatementRequest(string Reason);

public sealed record CreatePaymentAdjustmentRequest(
    string Reason,
    IReadOnlyList<CreatePaymentLineRequest>? Lines = null);

public sealed record SubmitPaymentStatementRequest(string? Comment = null);

public sealed record PaymentLineDto(
    Guid Id,
    string ServiceCode,
    string ServiceName,
    string Unit,
    decimal UnitPrice,
    decimal Quantity,
    decimal Amount,
    decimal VatRate,
    decimal VatAmount,
    decimal LineTotal);

public sealed record PaymentStatementDto(
    Guid Id,
    string StatementNumber,
    Guid ContractId,
    Guid CustomerId,
    Guid PeriodId,
    string PeriodCode,
    string PeriodName,
    decimal TotalAmount,
    decimal VatAmount,
    decimal GrandTotal,
    PaymentStatementStatus Status,
    string StatusName,
    Guid? ReconciledByUserId,
    string? ReconciledByName,
    DateTimeOffset? ReconciledAt,
    string? CustomerConfirmationNote,
    string? CancelReason,
    DateTimeOffset? CancelledAt,
    Guid? CancelledByUserId,
    string? CancelledByName,
    Guid? WorkflowInstanceId,
    DateTimeOffset CreatedAt,
    IReadOnlyList<PaymentLineDto> Lines,
    bool IsAdjustment = false,
    Guid? OriginalStatementId = null,
    string? OriginalStatementNumber = null,
    string? AdjustmentReason = null);

public sealed record PaymentCalculationPreviewDto(
    Guid PeriodId,
    string PeriodCode,
    string PeriodName,
    decimal TotalAmount,
    decimal VatAmount,
    decimal GrandTotal,
    IReadOnlyList<PaymentLineDto> Lines);
