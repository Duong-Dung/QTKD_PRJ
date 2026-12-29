using Qtkd.BuildingBlocks.Common;

namespace Qtkd.Modules.ESign.Entities;

/// <summary>
/// Trạng thái phiên ký điện tử tách biệt hoàn toàn với trạng thái duyệt nội bộ (TASK-96, PAY-06).
/// </summary>
public enum EsignSessionStatus
{
    Pending = 1,
    Signing = 2,
    Signed = 3,
    Failed = 4,
    Cancelled = 5
}

/// <summary>
/// Phiên ký điện tử lưu tại bảng esign.signing_sessions (TASK-96, TASK-97).
/// </summary>
public class EsignSession : AuditableEntity
{
    public Guid DocumentId { get; set; }
    public string DocumentType { get; set; } = "PaymentStatement";
    public string DocumentCode { get; set; } = string.Empty;
    public string DocumentHash { get; set; } = string.Empty;
    public string? ProviderSessionId { get; set; }
    public string ProviderName { get; set; } = "QTKD-ESign-Simulator";
    public string SignerName { get; set; } = string.Empty;
    public string SignerEmail { get; set; } = string.Empty;
    public string CallbackUrl { get; set; } = string.Empty;
    public EsignSessionStatus Status { get; set; } = EsignSessionStatus.Pending;
    public int AttemptNumber { get; set; } = 1;
    public Guid? PreviousSessionId { get; set; }
    public DateTimeOffset? SentAt { get; set; }
    public DateTimeOffset? SignedAt { get; set; }
    public string? FailureReason { get; set; }
    public string? LastWebhookEventId { get; set; }
    public int ProcessedWebhookCount { get; set; }

    public ICollection<EsignWebhookLog> WebhookLogs { get; set; } = new List<EsignWebhookLog>();
}

/// <summary>
/// Nhật ký callback webhook đã xử lý (chống callback trùng ở mức CSDL với unique index trên EventId — APR-06, PAY-07).
/// </summary>
public class EsignWebhookLog : BaseEntity
{
    public string EventId { get; set; } = string.Empty;
    public Guid SessionId { get; set; }
    public EsignSession? Session { get; set; }
    public string ReportedStatus { get; set; } = string.Empty;
    public string? Reason { get; set; }
    public string PayloadJson { get; set; } = "{}";
    public DateTimeOffset ReceivedAt { get; set; } = DateTimeOffset.UtcNow;
}
