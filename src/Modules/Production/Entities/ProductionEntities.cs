using Qtkd.BuildingBlocks.Common;

namespace Qtkd.Modules.Production.Entities;

public enum BillingPeriodStatus
{
    Open = 1,
    Closed = 2
}

public class ProductionPeriod : AuditableEntity
{
    public Guid ContractId { get; set; }
    public string PeriodCode { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public DateOnly FromDate { get; set; }
    public DateOnly ToDate { get; set; }
    public BillingPeriodStatus Status { get; set; } = BillingPeriodStatus.Open;
    public bool IsLocked { get; set; } = false;
    public DateTimeOffset? LockedAt { get; set; }
    public string? LockedBy { get; set; }
    public Guid? ClosedByUserId { get; set; }

    public ICollection<ProductionRecord> Records { get; set; } = new List<ProductionRecord>();
    public ICollection<BillingPeriodUnlockLog> UnlockLogs { get; set; } = new List<BillingPeriodUnlockLog>();
}

public class BillingPeriodUnlockLog : BaseEntity
{
    public Guid PeriodId { get; set; }
    public ProductionPeriod? Period { get; set; }

    public Guid UnlockedByUserId { get; set; }
    public string UnlockedByName { get; set; } = string.Empty;
    public DateTimeOffset UnlockedAt { get; set; } = DateTimeOffset.UtcNow;
    public string Reason { get; set; } = string.Empty;
}

public class ProductionRecord : AuditableEntity
{
    public Guid PeriodId { get; set; }
    public ProductionPeriod? Period { get; set; }

    public Guid ContractId { get; set; }
    public Guid CustomerId { get; set; }
    public string ServiceCode { get; set; } = string.Empty;
    public DateOnly OccurredDate { get; set; }
    public decimal Quantity { get; set; }
    public string Unit { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;

    public bool IsReconciled { get; set; } = false;
    public Guid? ReconciledPaymentId { get; set; }
}
