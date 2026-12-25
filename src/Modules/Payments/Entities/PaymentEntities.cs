using Qtkd.BuildingBlocks.Common;

namespace Qtkd.Modules.Payments.Entities;

public enum PaymentStatementStatus
{
    Draft = 1,
    Calculated = 2,
    Reconciled = 3,
    Submitted = 4,
    Approved = 5,
    Rejected = 6,
    RevisionRequested = 7,
    Signing = 8,
    Signed = 9,
    Issued = 10,
    Cancelled = 11
}

public class PaymentStatement : AuditableEntity
{
    public string StatementNumber { get; set; } = string.Empty;
    public Guid ContractId { get; set; }
    public Guid CustomerId { get; set; }
    public Guid PeriodId { get; set; }
    public string PeriodCode { get; set; } = string.Empty;
    public string PeriodName { get; set; } = string.Empty;

    public decimal TotalAmount { get; set; }
    public decimal VatAmount { get; set; }
    public decimal GrandTotal { get; set; }

    public PaymentStatementStatus Status { get; set; } = PaymentStatementStatus.Draft;

    /// <summary>
    /// Thông tin đối soát bởi Khai thác (TASK-91, TASK-93).
    /// </summary>
    public Guid? ReconciledByUserId { get; set; }
    public string? ReconciledByName { get; set; }
    public DateTimeOffset? ReconciledAt { get; set; }
    public string? CustomerConfirmationNote { get; set; }

    /// <summary>
    /// Thông tin hủy bảng thanh toán chưa duyệt (TASK-92).
    /// </summary>
    public string? CancelReason { get; set; }
    public DateTimeOffset? CancelledAt { get; set; }
    public Guid? CancelledByUserId { get; set; }
    public string? CancelledByName { get; set; }

    public Guid? WorkflowInstanceId { get; set; }

    /// <summary>
    /// Đánh dấu đây là hồ sơ điều chỉnh thay thế hoặc bù trừ (PAY-05).
    /// </summary>
    public bool IsAdjustment { get; set; } = false;
    public Guid? OriginalStatementId { get; set; }
    public string? AdjustmentReason { get; set; }

    public ICollection<PaymentLine> Lines { get; set; } = new List<PaymentLine>();
}

public class PaymentLine : BaseEntity
{
    public Guid StatementId { get; set; }
    public PaymentStatement? Statement { get; set; }

    public string ServiceCode { get; set; } = string.Empty;
    public string ServiceName { get; set; } = string.Empty;
    public string Unit { get; set; } = string.Empty;

    /// <summary>
    /// Đơn giá snapshot tại thời điểm tính phí (PAY-03).
    /// </summary>
    public decimal UnitPrice { get; set; }
    public decimal Quantity { get; set; }
    public decimal Amount { get; set; }
    public decimal VatRate { get; set; } = 0.10m;
    public decimal VatAmount { get; set; }
    public decimal LineTotal { get; set; }
}
