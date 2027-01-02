using System.Text.Json;
using Qtkd.BuildingBlocks.Contracts;
using Qtkd.BuildingBlocks.Outbox;
using Qtkd.Modules.Notification.DTOs;
using Qtkd.Modules.Notification.Entities;
using Qtkd.Modules.Notification.Services;

namespace Qtkd.Modules.Notification.Handlers;

/// <summary>
/// Lắng nghe sự kiện <c>ESign.SessionSigned</c> khi ký điện tử hoàn tất (TASK-102).
/// </summary>
public sealed class ESignSignedNotificationHandler(
    INotificationService notificationService,
    INotificationDocumentLookup documentLookup) : IOutboxEventHandler
{
    public string EventType => OutboxEventTypes.ESignSessionSigned;

    public Task HandleAsync(OutboxMessage message, CancellationToken ct = default)
        => ESignOutcomeNotificationHelper.HandleAsync(
            message,
            NotificationTypes.ESignSigned,
            includeAllOwners: true,
            notificationService,
            documentLookup,
            ct);
}

/// <summary>
/// Lắng nghe sự kiện <c>ESign.SessionFailed</c> khi ký điện tử thất bại (TASK-102).
/// </summary>
public sealed class ESignFailedNotificationHandler(
    INotificationService notificationService,
    INotificationDocumentLookup documentLookup) : IOutboxEventHandler
{
    public string EventType => OutboxEventTypes.ESignSessionFailed;

    public Task HandleAsync(OutboxMessage message, CancellationToken ct = default)
        => ESignOutcomeNotificationHelper.HandleAsync(
            message,
            NotificationTypes.ESignFailed,
            includeAllOwners: false,
            notificationService,
            documentLookup,
            ct);
}

/// <summary>
/// Lắng nghe sự kiện <c>ESign.SessionCancelled</c> khi phiên ký điện tử bị hủy (TASK-102).
/// </summary>
public sealed class ESignCancelledNotificationHandler(
    INotificationService notificationService,
    INotificationDocumentLookup documentLookup) : IOutboxEventHandler
{
    public string EventType => OutboxEventTypes.ESignSessionCancelled;

    public Task HandleAsync(OutboxMessage message, CancellationToken ct = default)
        => ESignOutcomeNotificationHelper.HandleAsync(
            message,
            NotificationTypes.ESignCancelled,
            includeAllOwners: false,
            notificationService,
            documentLookup,
            ct);
}

internal static class ESignOutcomeNotificationHelper
{
    public static async Task HandleAsync(
        OutboxMessage message,
        string notificationType,
        bool includeAllOwners,
        INotificationService notificationService,
        INotificationDocumentLookup documentLookup,
        CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(message.Payload);
        var root = doc.RootElement;

        var documentType = OutboxPayloadHelper.GetString(root, "documentType") ?? "PaymentStatement";
        var documentId = OutboxPayloadHelper.GetNullableGuid(root, "documentId") ?? message.AggregateId;
        var documentCode = OutboxPayloadHelper.GetString(root, "documentCode");
        var reason = OutboxPayloadHelper.GetString(root, "reason");
        var initiatedByUserId = OutboxPayloadHelper.GetNullableGuid(root, "initiatedByUserId");

        var docContext = documentId.HasValue
            ? await documentLookup.GetDocumentContextAsync(documentType, documentId.Value, ct)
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

        AddRecipient(initiatedByUserId);
        if (docContext is not null)
        {
            foreach (var paymentOwnerId in docContext.PaymentOwnerUserIds)
            {
                AddRecipient(paymentOwnerId);
            }

            if (includeAllOwners || recipients.Count == 0)
            {
                foreach (var ownerId in docContext.OwnerUserIds)
                {
                    AddRecipient(ownerId);
                }
            }
        }

        if (recipients.Count == 0)
        {
            return;
        }

        var effectiveCode = string.IsNullOrWhiteSpace(documentCode) ? docContext?.DocumentCode : documentCode;
        var displayDoc = NotificationFormattingHelper.BuildDocumentDisplay(documentType, effectiveCode, documentId);

        string title;
        string content;

        switch (notificationType)
        {
            case NotificationTypes.ESignSigned:
                title = $"Ký điện tử hoàn tất: {displayDoc}";
                content = $"{displayDoc} đã hoàn tất ký điện tử thành công.";
                break;

            case NotificationTypes.ESignFailed:
                title = $"Ký điện tử thất bại: {displayDoc}";
                content = string.IsNullOrWhiteSpace(reason)
                    ? $"{displayDoc} ký điện tử thất bại. Vui lòng kiểm tra và thử ký lại."
                    : $"{displayDoc} ký điện tử thất bại. Lý do: {reason.Trim()}.";
                break;

            default:
                title = $"Phiên ký điện tử bị hủy: {displayDoc}";
                content = string.IsNullOrWhiteSpace(reason)
                    ? $"Phiên ký điện tử cho {displayDoc} đã bị hủy."
                    : $"Phiên ký điện tử cho {displayDoc} đã bị hủy. Lý do: {reason.Trim()}.";
                break;
        }

        var actionUrl = NotificationFormattingHelper.BuildActionUrl(documentType, documentId, docContext?.ContractId);
        var requests = recipients
            .Select(userId => new CreateNotificationRequest(
                UserId: userId,
                Title: title,
                Content: content,
                Type: notificationType,
                EntityType: documentType,
                EntityId: documentId,
                ActionUrl: actionUrl,
                DeduplicationKey: $"outbox:{message.Id:N}:user:{userId:N}"))
            .ToArray();

        await notificationService.CreateBatchAsync(requests, ct);
    }
}
