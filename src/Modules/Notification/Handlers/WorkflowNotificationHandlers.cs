using System.Text.Json;
using Qtkd.BuildingBlocks.Contracts;
using Qtkd.BuildingBlocks.Outbox;
using Qtkd.Modules.Notification.DTOs;
using Qtkd.Modules.Notification.Entities;
using Qtkd.Modules.Notification.Services;

namespace Qtkd.Modules.Notification.Handlers;

/// <summary>
/// Lắng nghe sự kiện <c>Workflow.StepAssigned</c> (khi trình duyệt bước 1 hoặc chuyển sang bước duyệt tiếp theo)
/// và gửi thông báo tới đúng người được giao xử lý bước hiện tại (TASK-102).
/// </summary>
public sealed class WorkflowStepAssignedNotificationHandler(
    INotificationService notificationService,
    INotificationDocumentLookup documentLookup) : IOutboxEventHandler
{
    public string EventType => OutboxEventTypes.WorkflowStepAssigned;

    public async Task HandleAsync(OutboxMessage message, CancellationToken ct = default)
    {
        using var doc = JsonDocument.Parse(message.Payload);
        var root = doc.RootElement;

        var assigneeUserId = OutboxPayloadHelper.GetGuid(root, "assigneeUserId");
        if (assigneeUserId == Guid.Empty)
        {
            return;
        }

        var entityType = OutboxPayloadHelper.GetString(root, "entityType");
        var entityId = OutboxPayloadHelper.GetNullableGuid(root, "entityId") ?? message.AggregateId;
        var stepOrder = OutboxPayloadHelper.GetInt(root, "stepOrder", 1);
        var stepName = OutboxPayloadHelper.GetString(root, "stepName");
        var isSubmission = OutboxPayloadHelper.GetBool(root, "isSubmission");
        var comment = OutboxPayloadHelper.GetString(root, "comment");

        var docContext = !string.IsNullOrWhiteSpace(entityType) && entityId.HasValue
            ? await documentLookup.GetDocumentContextAsync(entityType, entityId.Value, ct)
            : null;

        var displayDoc = NotificationFormattingHelper.BuildDocumentDisplay(entityType, docContext?.DocumentCode, entityId);
        var stepDisplay = string.IsNullOrWhiteSpace(stepName)
            ? $"bước {stepOrder}"
            : $"bước {stepOrder} ({stepName.Trim()})";

        var title = isSubmission
            ? $"Có hồ sơ mới cần phê duyệt: {displayDoc}"
            : $"Chuyển bước duyệt: {displayDoc}";

        var content = $"{displayDoc} đang chờ bạn phê duyệt tại {stepDisplay}.";
        if (!string.IsNullOrWhiteSpace(comment))
        {
            content += $" Ghi chú: {comment.Trim()}";
        }

        var actionUrl = NotificationFormattingHelper.BuildActionUrl(entityType, entityId, docContext?.ContractId);

        await notificationService.CreateBatchAsync(
            [
                new CreateNotificationRequest(
                    UserId: assigneeUserId,
                    Title: title,
                    Content: content,
                    Type: NotificationTypes.WorkflowPending,
                    EntityType: entityType,
                    EntityId: entityId,
                    ActionUrl: actionUrl,
                    DeduplicationKey: $"outbox:{message.Id:N}:user:{assigneeUserId:N}")
            ],
            ct);
    }
}

/// <summary>
/// Lắng nghe sự kiện <c>Workflow.Approved</c> khi hồ sơ được phê duyệt hoàn tất (TASK-102).
/// </summary>
public sealed class WorkflowApprovedNotificationHandler(
    INotificationService notificationService,
    INotificationDocumentLookup documentLookup) : IOutboxEventHandler
{
    public string EventType => OutboxEventTypes.WorkflowApproved;

    public async Task HandleAsync(OutboxMessage message, CancellationToken ct = default)
    {
        await WorkflowOutcomeNotificationHelper.HandleOutcomeAsync(
            message,
            NotificationTypes.WorkflowApproved,
            notificationService,
            documentLookup,
            ct);
    }
}

/// <summary>
/// Lắng nghe sự kiện <c>Workflow.Rejected</c> khi hồ sơ bị từ chối (TASK-102).
/// </summary>
public sealed class WorkflowRejectedNotificationHandler(
    INotificationService notificationService,
    INotificationDocumentLookup documentLookup) : IOutboxEventHandler
{
    public string EventType => OutboxEventTypes.WorkflowRejected;

    public async Task HandleAsync(OutboxMessage message, CancellationToken ct = default)
    {
        await WorkflowOutcomeNotificationHelper.HandleOutcomeAsync(
            message,
            NotificationTypes.WorkflowRejected,
            notificationService,
            documentLookup,
            ct);
    }
}

/// <summary>
/// Lắng nghe sự kiện <c>Workflow.RevisionRequested</c> khi hồ sơ bị yêu cầu chỉnh sửa (TASK-102).
/// </summary>
public sealed class WorkflowRevisionRequestedNotificationHandler(
    INotificationService notificationService,
    INotificationDocumentLookup documentLookup) : IOutboxEventHandler
{
    public string EventType => OutboxEventTypes.WorkflowRevisionRequested;

    public async Task HandleAsync(OutboxMessage message, CancellationToken ct = default)
    {
        await WorkflowOutcomeNotificationHelper.HandleOutcomeAsync(
            message,
            NotificationTypes.WorkflowRevisionRequested,
            notificationService,
            documentLookup,
            ct);
    }
}

internal static class WorkflowOutcomeNotificationHelper
{
    public static async Task HandleOutcomeAsync(
        OutboxMessage message,
        string notificationType,
        INotificationService notificationService,
        INotificationDocumentLookup documentLookup,
        CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(message.Payload);
        var root = doc.RootElement;

        var entityType = OutboxPayloadHelper.GetString(root, "entityType");
        var entityId = OutboxPayloadHelper.GetNullableGuid(root, "entityId") ?? message.AggregateId;
        var startedByUserId = OutboxPayloadHelper.GetNullableGuid(root, "startedByUserId");
        var stepOrder = OutboxPayloadHelper.GetInt(root, "stepOrder", 1);
        var stepName = OutboxPayloadHelper.GetString(root, "stepName");
        var comment = OutboxPayloadHelper.GetString(root, "comment");

        var docContext = !string.IsNullOrWhiteSpace(entityType) && entityId.HasValue
            ? await documentLookup.GetDocumentContextAsync(entityType, entityId.Value, ct)
            : null;

        var recipients = new List<Guid>();
        var seen = new HashSet<Guid>();

        void AddRecipient(Guid? userId)
        {
            if (userId.HasValue && userId.Value != Guid.Empty && seen.Add(userId.Value))
            {
                recipients.Add(userId.Value);
            }
        }

        AddRecipient(startedByUserId);
        if (docContext is not null)
        {
            foreach (var ownerId in docContext.OwnerUserIds)
            {
                AddRecipient(ownerId);
            }

            if (notificationType == NotificationTypes.WorkflowApproved)
            {
                foreach (var paymentOwnerId in docContext.PaymentOwnerUserIds)
                {
                    AddRecipient(paymentOwnerId);
                }
            }
        }

        if (recipients.Count == 0)
        {
            return;
        }

        var displayDoc = NotificationFormattingHelper.BuildDocumentDisplay(entityType, docContext?.DocumentCode, entityId);
        var stepDisplay = string.IsNullOrWhiteSpace(stepName)
            ? $"bước {stepOrder}"
            : $"bước {stepOrder} ({stepName.Trim()})";

        string title;
        string content;

        switch (notificationType)
        {
            case NotificationTypes.WorkflowApproved:
                title = $"Hồ sơ đã được duyệt hoàn tất: {displayDoc}";
                content = $"{displayDoc} đã được phê duyệt hoàn tất quy trình.";
                if (!string.IsNullOrWhiteSpace(comment))
                {
                    content += $" Ghi chú: {comment.Trim()}";
                }
                break;

            case NotificationTypes.WorkflowRejected:
                title = $"Hồ sơ bị từ chối: {displayDoc}";
                content = $"{displayDoc} đã bị từ chối tại {stepDisplay}.";
                if (!string.IsNullOrWhiteSpace(comment))
                {
                    content += $" Lý do: {comment.Trim()}";
                }
                break;

            default:
                title = $"Hồ sơ yêu cầu chỉnh sửa: {displayDoc}";
                content = $"{displayDoc} được yêu cầu chỉnh sửa tại {stepDisplay}.";
                if (!string.IsNullOrWhiteSpace(comment))
                {
                    content += $" Yêu cầu: {comment.Trim()}";
                }
                break;
        }

        var actionUrl = NotificationFormattingHelper.BuildActionUrl(entityType, entityId, docContext?.ContractId);
        var requests = recipients
            .Select(userId => new CreateNotificationRequest(
                UserId: userId,
                Title: title,
                Content: content,
                Type: notificationType,
                EntityType: entityType,
                EntityId: entityId,
                ActionUrl: actionUrl,
                DeduplicationKey: $"outbox:{message.Id:N}:user:{userId:N}"))
            .ToArray();

        await notificationService.CreateBatchAsync(requests, ct);
    }
}

internal static class OutboxPayloadHelper
{
    public static string? GetString(JsonElement root, string propertyName)
    {
        if (root.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String)
        {
            return prop.GetString();
        }

        return null;
    }

    public static Guid GetGuid(JsonElement root, string propertyName)
        => GetNullableGuid(root, propertyName) ?? Guid.Empty;

    public static Guid? GetNullableGuid(JsonElement root, string propertyName)
    {
        if (root.TryGetProperty(propertyName, out var prop)
            && prop.ValueKind == JsonValueKind.String
            && Guid.TryParse(prop.GetString(), out var parsed))
        {
            return parsed;
        }

        return null;
    }

    public static int GetInt(JsonElement root, string propertyName, int fallback = 0)
    {
        if (root.TryGetProperty(propertyName, out var prop)
            && prop.ValueKind == JsonValueKind.Number
            && prop.TryGetInt32(out var parsed))
        {
            return parsed;
        }

        return fallback;
    }

    public static bool GetBool(JsonElement root, string propertyName, bool fallback = false)
    {
        if (root.TryGetProperty(propertyName, out var prop)
            && prop.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            return prop.GetBoolean();
        }

        return fallback;
    }
}
