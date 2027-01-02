using Microsoft.EntityFrameworkCore;
using Npgsql;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Notification.DTOs;
using Qtkd.Modules.Notification.Entities;
using Qtkd.Modules.Notification.Persistence;

namespace Qtkd.Modules.Notification.Services;

public interface INotificationService
{
    Task<NotificationListResponseDto> GetForUserAsync(
        Guid userId,
        NotificationQuery query,
        CancellationToken ct = default);

    Task<UnreadNotificationCountDto> GetUnreadCountAsync(
        Guid userId,
        CancellationToken ct = default);

    Task<MarkNotificationReadResultDto> MarkAsReadAsync(
        Guid userId,
        Guid notificationId,
        CancellationToken ct = default);

    Task<MarkAllNotificationsReadResultDto> MarkAllAsReadAsync(
        Guid userId,
        CancellationToken ct = default);

    Task<int> CreateBatchAsync(
        IReadOnlyCollection<CreateNotificationRequest> requests,
        CancellationToken ct = default);
}

public sealed class NotificationService(
    NotificationDbContext dbContext,
    TimeProvider clock) : INotificationService
{
    public async Task<NotificationListResponseDto> GetForUserAsync(
        Guid userId,
        NotificationQuery query,
        CancellationToken ct = default)
    {
        if (userId == Guid.Empty)
        {
            throw new UnauthorizedException();
        }

        var pageIndex = Math.Max(1, query.PageIndex);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);
        var typeFilter = string.IsNullOrWhiteSpace(query.Type) ? null : query.Type.Trim();

        var baseQuery = dbContext.Notifications
            .AsNoTracking()
            .Where(n => n.UserId == userId);

        var unreadCount = await baseQuery.CountAsync(n => !n.IsRead, ct);

        var filtered = baseQuery;
        if (query.UnreadOnly == true)
        {
            filtered = filtered.Where(n => !n.IsRead);
        }

        if (typeFilter is not null)
        {
            filtered = filtered.Where(n => n.Type == typeFilter);
        }

        var totalCount = await filtered.CountAsync(ct);
        var totalPages = pageSize > 0 ? (int)Math.Ceiling((double)totalCount / pageSize) : 0;

        var items = await filtered
            .OrderByDescending(n => n.CreatedAt)
            .ThenByDescending(n => n.Id)
            .Skip((pageIndex - 1) * pageSize)
            .Take(pageSize)
            .Select(n => new NotificationDto(
                n.Id,
                n.UserId,
                n.Title,
                n.Content,
                n.Type,
                n.EntityType,
                n.EntityId,
                n.IsRead,
                n.ReadAt,
                n.ActionUrl,
                n.CreatedAt))
            .ToListAsync(ct);

        return new NotificationListResponseDto(
            items,
            pageIndex,
            pageSize,
            totalCount,
            totalPages,
            HasPreviousPage: pageIndex > 1,
            HasNextPage: pageIndex < totalPages,
            UnreadCount: unreadCount);
    }

    public async Task<UnreadNotificationCountDto> GetUnreadCountAsync(
        Guid userId,
        CancellationToken ct = default)
    {
        if (userId == Guid.Empty)
        {
            throw new UnauthorizedException();
        }

        var count = await dbContext.Notifications
            .AsNoTracking()
            .CountAsync(n => n.UserId == userId && !n.IsRead, ct);

        return new UnreadNotificationCountDto(count);
    }

    public async Task<MarkNotificationReadResultDto> MarkAsReadAsync(
        Guid userId,
        Guid notificationId,
        CancellationToken ct = default)
    {
        if (userId == Guid.Empty)
        {
            throw new UnauthorizedException();
        }

        if (notificationId == Guid.Empty)
        {
            throw new ValidationAppException(nameof(notificationId), "Mã thông báo không hợp lệ.");
        }

        var notification = await dbContext.Notifications
            .FirstOrDefaultAsync(n => n.Id == notificationId, ct)
            ?? throw new NotFoundException("Thông báo", notificationId);

        if (notification.UserId != userId)
        {
            throw new ForbiddenException("Bạn chỉ có thể thao tác trên thông báo của chính mình.");
        }

        if (!notification.IsRead)
        {
            var now = clock.GetUtcNow().ToUniversalTime();
            notification.IsRead = true;
            notification.ReadAt = now;
            notification.UpdatedAt = now;
            await dbContext.SaveChangesAsync(ct);
        }

        var unreadCount = await dbContext.Notifications
            .AsNoTracking()
            .CountAsync(n => n.UserId == userId && !n.IsRead, ct);

        return new MarkNotificationReadResultDto(MapToDto(notification), unreadCount);
    }

    public async Task<MarkAllNotificationsReadResultDto> MarkAllAsReadAsync(
        Guid userId,
        CancellationToken ct = default)
    {
        if (userId == Guid.Empty)
        {
            throw new UnauthorizedException();
        }

        var unread = await dbContext.Notifications
            .Where(n => n.UserId == userId && !n.IsRead)
            .ToListAsync(ct);

        if (unread.Count == 0)
        {
            return new MarkAllNotificationsReadResultDto(0, 0);
        }

        var now = clock.GetUtcNow().ToUniversalTime();
        foreach (var item in unread)
        {
            item.IsRead = true;
            item.ReadAt = now;
            item.UpdatedAt = now;
        }

        await dbContext.SaveChangesAsync(ct);
        return new MarkAllNotificationsReadResultDto(unread.Count, 0);
    }

    public async Task<int> CreateBatchAsync(
        IReadOnlyCollection<CreateNotificationRequest> requests,
        CancellationToken ct = default)
    {
        if (requests.Count == 0)
        {
            return 0;
        }

        var sanitized = new List<NotificationMessage>(requests.Count);
        var seenBatchKeys = new HashSet<string>(StringComparer.Ordinal);
        var candidateKeys = new List<string>();
        var now = clock.GetUtcNow().ToUniversalTime();

        foreach (var req in requests)
        {
            if (req.UserId == Guid.Empty
                || string.IsNullOrWhiteSpace(req.Title)
                || string.IsNullOrWhiteSpace(req.Content))
            {
                continue;
            }

            var dedupKey = NotificationFormattingHelper.TruncateNullable(req.DeduplicationKey, 200);
            if (dedupKey is not null)
            {
                if (!seenBatchKeys.Add(dedupKey))
                {
                    continue;
                }

                candidateKeys.Add(dedupKey);
            }

            var type = string.IsNullOrWhiteSpace(req.Type)
                ? NotificationTypes.System
                : NotificationFormattingHelper.Truncate(req.Type, 50);

            sanitized.Add(new NotificationMessage
            {
                Id = Guid.CreateVersion7(),
                UserId = req.UserId,
                Title = NotificationFormattingHelper.Truncate(req.Title, 256),
                Content = NotificationFormattingHelper.Truncate(req.Content, 1000),
                Type = type,
                EntityType = NotificationFormattingHelper.TruncateNullable(req.EntityType, 50),
                EntityId = req.EntityId.HasValue && req.EntityId.Value != Guid.Empty ? req.EntityId : null,
                IsRead = false,
                ReadAt = null,
                ActionUrl = NotificationFormattingHelper.TruncateNullable(req.ActionUrl, 500),
                DeduplicationKey = dedupKey,
                CreatedAt = now
            });
        }

        if (sanitized.Count == 0)
        {
            return 0;
        }

        if (candidateKeys.Count > 0)
        {
            var existingKeys = await dbContext.Notifications
                .AsNoTracking()
                .Where(n => n.DeduplicationKey != null && candidateKeys.Contains(n.DeduplicationKey))
                .Select(n => n.DeduplicationKey!)
                .ToListAsync(ct);

            if (existingKeys.Count > 0)
            {
                var existingSet = new HashSet<string>(existingKeys, StringComparer.Ordinal);
                sanitized = sanitized
                    .Where(n => n.DeduplicationKey is null || !existingSet.Contains(n.DeduplicationKey))
                    .ToList();
            }
        }

        if (sanitized.Count == 0)
        {
            return 0;
        }

        dbContext.Notifications.AddRange(sanitized);

        try
        {
            await dbContext.SaveChangesAsync(ct);
            return sanitized.Count;
        }
        catch (DbUpdateException ex) when (IsDeduplicationUniqueViolation(ex))
        {
            // Tranh chấp ghi đồng thời cùng deduplication_key -> rơi về chèn từng bản ghi để không mất các bản ghi hợp lệ khác.
            dbContext.ChangeTracker.Clear();
            var inserted = 0;

            foreach (var item in sanitized)
            {
                if (item.DeduplicationKey is not null)
                {
                    var exists = await dbContext.Notifications
                        .AsNoTracking()
                        .AnyAsync(n => n.DeduplicationKey == item.DeduplicationKey, ct);
                    if (exists)
                    {
                        continue;
                    }
                }

                dbContext.Notifications.Add(item);
                try
                {
                    await dbContext.SaveChangesAsync(ct);
                    inserted++;
                }
                catch (DbUpdateException innerEx) when (IsDeduplicationUniqueViolation(innerEx))
                {
                    dbContext.ChangeTracker.Clear();
                }
            }

            return inserted;
        }
    }

    private static bool IsDeduplicationUniqueViolation(DbUpdateException ex) =>
        ex.InnerException is PostgresException pgEx
        && pgEx.SqlState == PostgresErrorCodes.UniqueViolation;

    private static NotificationDto MapToDto(NotificationMessage n) => new(
        n.Id,
        n.UserId,
        n.Title,
        n.Content,
        n.Type,
        n.EntityType,
        n.EntityId,
        n.IsRead,
        n.ReadAt,
        n.ActionUrl,
        n.CreatedAt);
}
