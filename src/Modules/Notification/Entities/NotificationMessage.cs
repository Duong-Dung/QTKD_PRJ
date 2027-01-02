using Qtkd.BuildingBlocks.Common;

namespace Qtkd.Modules.Notification.Entities;

/// <summary>
/// Các loại thông báo chuẩn trong hệ thống QTKD (TASK-102).
/// </summary>
public static class NotificationTypes
{
    public const string WorkflowPending = "WorkflowPending";
    public const string WorkflowApproved = "WorkflowApproved";
    public const string WorkflowRejected = "WorkflowRejected";
    public const string WorkflowRevisionRequested = "WorkflowRevisionRequested";
    public const string ESignSigned = "ESignSigned";
    public const string ESignFailed = "ESignFailed";
    public const string ESignCancelled = "ESignCancelled";
    public const string ContractExpiring = "ContractExpiring";
    public const string System = "System";
}

/// <summary>
/// Thực thể bảng <c>notifications.notifications</c> lưu thông báo in-app cho người dùng (TASK-102).
/// </summary>
public class NotificationMessage : BaseEntity
{
    public Guid UserId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public string Type { get; set; } = NotificationTypes.System;
    public string? EntityType { get; set; }
    public Guid? EntityId { get; set; }
    public bool IsRead { get; set; } = false;
    public DateTimeOffset? ReadAt { get; set; }
    public string? ActionUrl { get; set; }

    /// <summary>
    /// Khóa chống gửi trùng (Outbox retry idempotency &amp; chống lặp nhắc hợp đồng sắp hết hạn).
    /// </summary>
    public string? DeduplicationKey { get; set; }
}
