using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Notification.DTOs;
using Qtkd.Modules.Notification.Services;

namespace Qtkd.Modules.Notification.Controllers;

/// <summary>
/// REST API thông báo cho người dùng hiện tại theo JWT (TASK-102).
/// </summary>
[ApiController]
[Route("api/v1/notifications")]
[Tags("Notification")]
public class NotificationController(INotificationService notificationService) : ControllerBase
{
    private Guid GetActorId()
    {
        var raw = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return Guid.TryParse(raw, out var id) && id != Guid.Empty ? id : throw new UnauthorizedException();
    }

    [HttpGet("info")]
    [AllowAnonymous]
    public IActionResult GetModuleInfo()
    {
        return Ok(new
        {
            Module = "Notification",
            Status = "Active",
            Description = "Hệ thống thông báo bất đồng bộ qua Outbox Pattern và nhắc hợp đồng sắp hết hạn (TASK-102)",
            Endpoints = new[]
            {
                "GET /api/v1/notifications",
                "GET /api/v1/notifications/unread-count",
                "PATCH /api/v1/notifications/{id}/read",
                "PATCH /api/v1/notifications/read-all"
            }
        });
    }

    /// <summary>
    /// Lấy danh sách thông báo có phân trang của người dùng hiện tại kèm tổng số chưa đọc (<c>unreadCount</c>).
    /// </summary>
    [HttpGet]
    [Authorize]
    [ProducesResponseType(typeof(NotificationListResponseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<NotificationListResponseDto>> GetMyNotifications(
        [FromQuery] NotificationQuery query,
        CancellationToken ct)
    {
        if (Request.Query.ContainsKey("userId"))
        {
            throw new ValidationAppException(
                "userId",
                "API thông báo chỉ lấy dữ liệu của người dùng đang đăng nhập theo JWT; không nhận userId từ client.");
        }

        var result = await notificationService.GetForUserAsync(GetActorId(), query, ct);
        return Ok(result);
    }

    /// <summary>
    /// Lấy số lượng thông báo chưa đọc của người dùng hiện tại (phục vụ badge chuông thông báo).
    /// </summary>
    [HttpGet("unread-count")]
    [Authorize]
    [ProducesResponseType(typeof(UnreadNotificationCountDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<UnreadNotificationCountDto>> GetUnreadCount(CancellationToken ct)
    {
        var result = await notificationService.GetUnreadCountAsync(GetActorId(), ct);
        return Ok(result);
    }

    /// <summary>
    /// Đánh dấu đã đọc 1 thông báo (chỉ thao tác được trên thông báo của chính người dùng hiện tại).
    /// </summary>
    [HttpPatch("{id:guid}/read")]
    [Authorize]
    [ProducesResponseType(typeof(MarkNotificationReadResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<MarkNotificationReadResultDto>> MarkAsRead(
        [FromRoute] Guid id,
        CancellationToken ct)
    {
        var result = await notificationService.MarkAsReadAsync(GetActorId(), id, ct);
        return Ok(result);
    }

    /// <summary>
    /// Đánh dấu đã đọc toàn bộ thông báo chưa đọc của người dùng hiện tại.
    /// </summary>
    [HttpPatch("read-all")]
    [Authorize]
    [ProducesResponseType(typeof(MarkAllNotificationsReadResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<MarkAllNotificationsReadResultDto>> MarkAllAsRead(CancellationToken ct)
    {
        var result = await notificationService.MarkAllAsReadAsync(GetActorId(), ct);
        return Ok(result);
    }
}
