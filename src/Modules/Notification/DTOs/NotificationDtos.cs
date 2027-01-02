namespace Qtkd.Modules.Notification.DTOs;

public sealed record NotificationDto(
    Guid Id,
    Guid UserId,
    string Title,
    string Content,
    string Type,
    string? EntityType,
    Guid? EntityId,
    bool IsRead,
    DateTimeOffset? ReadAt,
    string? ActionUrl,
    DateTimeOffset CreatedAt);

public sealed class NotificationQuery
{
    public int PageIndex { get; init; } = 1;
    public int PageSize { get; init; } = 20;
    public bool? UnreadOnly { get; init; }
    public string? Type { get; init; }
}

public sealed record NotificationListResponseDto(
    IReadOnlyList<NotificationDto> Items,
    int PageIndex,
    int PageSize,
    int TotalCount,
    int TotalPages,
    bool HasPreviousPage,
    bool HasNextPage,
    int UnreadCount);

public sealed record UnreadNotificationCountDto(int UnreadCount);

public sealed record MarkNotificationReadResultDto(
    NotificationDto Notification,
    int UnreadCount);

public sealed record MarkAllNotificationsReadResultDto(
    int MarkedCount,
    int UnreadCount);

public sealed record CreateNotificationRequest(
    Guid UserId,
    string Title,
    string Content,
    string Type,
    string? EntityType = null,
    Guid? EntityId = null,
    string? ActionUrl = null,
    string? DeduplicationKey = null);
