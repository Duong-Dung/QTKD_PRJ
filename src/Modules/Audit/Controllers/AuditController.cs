using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Common;
using Qtkd.Modules.Audit.Persistence;

namespace Qtkd.Modules.Audit.Controllers;

public sealed record AuditLogDto(
    Guid Id,
    string EntityType,
    string EntityId,
    string Action,
    string Actor,
    DateTimeOffset Timestamp,
    string? BeforeJson,
    string? AfterJson,
    string? Note,
    string? CorrelationId);

[ApiController]
[Route("api/v1/audit")]
[Tags("Audit")]
public class AuditController(AuditDbContext db) : ControllerBase
{
    [HttpGet("info")]
    public IActionResult GetModuleInfo()
    {
        return Ok(new
        {
            Module = "Audit",
            Status = "Active",
            Description = "Ghi nhận và tra cứu nhật ký kiểm toán (Audit Trail) bất biến qua snapshot JSON (4.10, T043, TASK-110, TASK-111)",
            Endpoints = new[]
            {
                "/api/v1/audit/logs",
                "/api/v1/audit/entity/{type}/{id}"
            }
        });
    }

    /// <summary>
    /// Lấy lịch sử thay đổi (audit snapshots) của một hồ sơ cụ thể.
    /// </summary>
    [Authorize]
    [HttpGet("entity/{type}/{id}")]
    [ProducesResponseType(typeof(IReadOnlyList<AuditLogDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<AuditLogDto>>> GetByEntity(
        [FromRoute] string type,
        [FromRoute] string id,
        CancellationToken ct = default)
    {
        var normalizedType = type.Trim().ToLowerInvariant();
        var normalizedId = id.Trim();

        var items = await db.AuditLogs
            .AsNoTracking()
            .Where(a => a.EntityType.ToLower() == normalizedType && a.EntityId == normalizedId)
            .OrderByDescending(a => a.Timestamp)
            .ThenByDescending(a => a.Id)
            .Take(200)
            .Select(a => new AuditLogDto(
                a.Id,
                a.EntityType,
                a.EntityId,
                a.Action,
                a.Actor,
                a.Timestamp,
                a.BeforeJson,
                a.AfterJson,
                a.Note,
                a.CorrelationId))
            .ToListAsync(ct);

        return Ok(items);
    }

    /// <summary>
    /// Tra cứu toàn bộ nhật ký kiểm toán hệ thống (chỉ Admin).
    /// </summary>
    [Authorize(Roles = "ADMIN")]
    [HttpGet("logs")]
    [ProducesResponseType(typeof(PagedResult<AuditLogDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<PagedResult<AuditLogDto>>> GetLogs(
        [FromQuery] string? entityType = null,
        [FromQuery] string? entityId = null,
        [FromQuery] string? action = null,
        [FromQuery] string? actor = null,
        [FromQuery] DateOnly? fromDate = null,
        [FromQuery] DateOnly? toDate = null,
        [FromQuery] int pageIndex = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
    {
        var safePageIndex = pageIndex < 1 ? 1 : pageIndex;
        var safePageSize = pageSize < 1 ? 20 : Math.Min(pageSize, 100);

        var query = db.AuditLogs.AsNoTracking().AsQueryable();

        if (!string.IsNullOrWhiteSpace(entityType))
        {
            var t = entityType.Trim().ToLowerInvariant();
            query = query.Where(a => a.EntityType.ToLower() == t);
        }

        if (!string.IsNullOrWhiteSpace(entityId))
        {
            var eid = entityId.Trim();
            query = query.Where(a => a.EntityId.Contains(eid));
        }

        if (!string.IsNullOrWhiteSpace(action))
        {
            var act = action.Trim().ToLowerInvariant();
            query = query.Where(a => a.Action.ToLower() == act);
        }

        if (!string.IsNullOrWhiteSpace(actor))
        {
            var ac = actor.Trim().ToLowerInvariant();
            query = query.Where(a => a.Actor.ToLower().Contains(ac));
        }

        if (fromDate.HasValue)
        {
            var fromUtc = new DateTimeOffset(fromDate.Value.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(7)).ToUniversalTime();
            query = query.Where(a => a.Timestamp >= fromUtc);
        }

        if (toDate.HasValue)
        {
            var toExclusiveUtc = new DateTimeOffset(toDate.Value.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(7)).ToUniversalTime();
            query = query.Where(a => a.Timestamp < toExclusiveUtc);
        }

        var totalCount = await query.CountAsync(ct);

        var items = await query
            .OrderByDescending(a => a.Timestamp)
            .ThenByDescending(a => a.Id)
            .Skip((safePageIndex - 1) * safePageSize)
            .Take(safePageSize)
            .Select(a => new AuditLogDto(
                a.Id,
                a.EntityType,
                a.EntityId,
                a.Action,
                a.Actor,
                a.Timestamp,
                a.BeforeJson,
                a.AfterJson,
                a.Note,
                a.CorrelationId))
            .ToListAsync(ct);

        return Ok(new PagedResult<AuditLogDto>
        {
            Items = items,
            TotalCount = totalCount,
            PageIndex = safePageIndex,
            PageSize = safePageSize
        });
    }
}
