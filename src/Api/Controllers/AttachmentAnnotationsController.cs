using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Qtkd.Api.Persistence;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Workflow.Entities;

namespace Qtkd.Api.Controllers;

/// <summary>
/// Ghim ghi chú / đánh dấu vùng cần chỉnh sửa trực tiếp trên tệp PDF hoặc ảnh đính kèm của hợp đồng & phụ lục.
/// </summary>
[ApiController]
[Authorize]
[Tags("Contracts")]
public sealed class AttachmentAnnotationsController : ControllerBase
{
    private readonly QtkdDbContext _db;

    public AttachmentAnnotationsController(QtkdDbContext db)
    {
        _db = db;
    }

    [HttpGet("/api/v1/contracts/{contractId:guid}/annotation-counts")]
    public async Task<IActionResult> GetCounts(Guid contractId, [FromQuery] Guid? addendumId, CancellationToken ct)
    {
        var actorId = GetActorId();
        if (actorId is null) return Forbid();

        if (!await CanAccessAsync(contractId, addendumId, actorId.Value, ct))
            return Forbid();

        var query = _db.AttachmentAnnotations.AsNoTracking()
            .Where(x => x.ContractId == contractId && x.Status == AnnotationStatus.Open);
        query = addendumId.HasValue
            ? query.Where(x => x.AddendumId == addendumId.Value)
            : query.Where(x => x.AddendumId == null);

        var counts = await query
            .GroupBy(x => x.AttachmentId)
            .Select(g => new { AttachmentId = g.Key, OpenCount = g.Count() })
            .ToDictionaryAsync(x => x.AttachmentId, x => x.OpenCount, ct);

        return Ok(counts);
    }

    [HttpGet("/api/v1/contracts/{contractId:guid}/attachments/{attachmentId:guid}/annotations")]
    public Task<IActionResult> ListForContract(Guid contractId, Guid attachmentId, CancellationToken ct) =>
        ListCoreAsync(contractId, null, attachmentId, ct);

    [HttpGet("/api/v1/contracts/{contractId:guid}/addenda/{addendumId:guid}/attachments/{attachmentId:guid}/annotations")]
    public Task<IActionResult> ListForAddendum(Guid contractId, Guid addendumId, Guid attachmentId, CancellationToken ct) =>
        ListCoreAsync(contractId, addendumId, attachmentId, ct);

    [HttpPost("/api/v1/contracts/{contractId:guid}/attachments/{attachmentId:guid}/annotations")]
    public Task<IActionResult> CreateForContract(
        Guid contractId,
        Guid attachmentId,
        [FromBody] CreateAttachmentAnnotationRequest request,
        CancellationToken ct) =>
        CreateCoreAsync(contractId, null, attachmentId, request, ct);

    [HttpPost("/api/v1/contracts/{contractId:guid}/addenda/{addendumId:guid}/attachments/{attachmentId:guid}/annotations")]
    public Task<IActionResult> CreateForAddendum(
        Guid contractId,
        Guid addendumId,
        Guid attachmentId,
        [FromBody] CreateAttachmentAnnotationRequest request,
        CancellationToken ct) =>
        CreateCoreAsync(contractId, addendumId, attachmentId, request, ct);

    [HttpPatch("/api/v1/contracts/{contractId:guid}/attachments/{attachmentId:guid}/annotations/{annotationId:guid}/status")]
    public Task<IActionResult> UpdateStatusForContract(
        Guid contractId,
        Guid attachmentId,
        Guid annotationId,
        [FromBody] UpdateAnnotationStatusRequest request,
        CancellationToken ct) =>
        UpdateStatusCoreAsync(contractId, null, attachmentId, annotationId, request, ct);

    [HttpPatch("/api/v1/contracts/{contractId:guid}/addenda/{addendumId:guid}/attachments/{attachmentId:guid}/annotations/{annotationId:guid}/status")]
    public Task<IActionResult> UpdateStatusForAddendum(
        Guid contractId,
        Guid addendumId,
        Guid attachmentId,
        Guid annotationId,
        [FromBody] UpdateAnnotationStatusRequest request,
        CancellationToken ct) =>
        UpdateStatusCoreAsync(contractId, addendumId, attachmentId, annotationId, request, ct);

    [HttpDelete("/api/v1/contracts/{contractId:guid}/attachments/{attachmentId:guid}/annotations/{annotationId:guid}")]
    public Task<IActionResult> DeleteForContract(Guid contractId, Guid attachmentId, Guid annotationId, CancellationToken ct) =>
        DeleteCoreAsync(contractId, null, attachmentId, annotationId, ct);

    [HttpDelete("/api/v1/contracts/{contractId:guid}/addenda/{addendumId:guid}/attachments/{attachmentId:guid}/annotations/{annotationId:guid}")]
    public Task<IActionResult> DeleteForAddendum(
        Guid contractId,
        Guid addendumId,
        Guid attachmentId,
        Guid annotationId,
        CancellationToken ct) =>
        DeleteCoreAsync(contractId, addendumId, attachmentId, annotationId, ct);

    private async Task<IActionResult> ListCoreAsync(Guid contractId, Guid? addendumId, Guid attachmentId, CancellationToken ct)
    {
        var actorId = GetActorId();
        if (actorId is null) return Forbid();

        var exists = await _db.ContractAttachments.AsNoTracking()
            .AnyAsync(x => x.Id == attachmentId && x.ContractId == contractId && x.AddendumId == addendumId, ct);
        if (!exists) return NotFound(new { message = "Không tìm thấy tệp đính kèm." });

        if (!await CanAccessAsync(contractId, addendumId, actorId.Value, ct))
            return Forbid();

        var items = await _db.AttachmentAnnotations.AsNoTracking()
            .Where(x => x.AttachmentId == attachmentId && x.ContractId == contractId && x.AddendumId == addendumId)
            .OrderBy(x => x.PageNumber)
            .ThenBy(x => x.CreatedAt)
            .Select(x => new AttachmentAnnotationResponse(
                x.Id,
                x.AttachmentId,
                x.ContractId,
                x.AddendumId,
                x.WorkflowInstanceId,
                x.PageNumber,
                x.PosX,
                x.PosY,
                x.Width,
                x.Height,
                x.Content,
                x.Status.ToString(),
                x.AuthorUserId,
                x.AuthorName,
                x.ResolvedByUserId,
                x.ResolvedByName,
                x.ResolvedAt,
                x.CreatedAt))
            .ToListAsync(ct);

        return Ok(items);
    }

    private async Task<IActionResult> CreateCoreAsync(
        Guid contractId,
        Guid? addendumId,
        Guid attachmentId,
        CreateAttachmentAnnotationRequest request,
        CancellationToken ct)
    {
        var actorId = GetActorId();
        if (actorId is null) return Forbid();

        var exists = await _db.ContractAttachments.AsNoTracking()
            .AnyAsync(x => x.Id == attachmentId && x.ContractId == contractId && x.AddendumId == addendumId, ct);
        if (!exists) return NotFound(new { message = "Không tìm thấy tệp đính kèm." });

        if (!await CanAccessAsync(contractId, addendumId, actorId.Value, ct))
            return Forbid();

        var content = request.Content?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(content))
            return BadRequest(new { message = "Nội dung ghi chú không được để trống." });
        if (content.Length > 1000)
            return BadRequest(new { message = "Nội dung ghi chú tối đa 1000 ký tự." });
        if (request.PageNumber < 1)
            return BadRequest(new { message = "Số trang phải lớn hơn hoặc bằng 1." });
        if (request.PosX < 0 || request.PosX > 100 || request.PosY < 0 || request.PosY > 100)
            return BadRequest(new { message = "Tọa độ ghim phải nằm trong khoảng 0 đến 100 (%)." });
        if (request.Width.HasValue && (request.Width <= 0 || request.Width > 100))
            return BadRequest(new { message = "Chiều rộng vùng chọn phải nằm trong khoảng (0, 100]." });
        if (request.Height.HasValue && (request.Height <= 0 || request.Height > 100))
            return BadRequest(new { message = "Chiều cao vùng chọn phải nằm trong khoảng (0, 100]." });

        var authorName = await ResolveDisplayNameAsync(actorId.Value, ct);
        var entity = new AttachmentAnnotation
        {
            Id = Guid.CreateVersion7(),
            AttachmentId = attachmentId,
            ContractId = contractId,
            AddendumId = addendumId,
            WorkflowInstanceId = request.WorkflowInstanceId,
            PageNumber = request.PageNumber,
            PosX = Math.Round(request.PosX, 3),
            PosY = Math.Round(request.PosY, 3),
            Width = request.Width.HasValue ? Math.Round(request.Width.Value, 3) : null,
            Height = request.Height.HasValue ? Math.Round(request.Height.Value, 3) : null,
            Content = content,
            Status = AnnotationStatus.Open,
            AuthorUserId = actorId.Value,
            AuthorName = authorName,
            CreatedBy = actorId.Value,
            CreatedAt = DateTimeOffset.UtcNow
        };

        _db.AttachmentAnnotations.Add(entity);
        await _db.SaveChangesAsync(ct);

        return StatusCode(StatusCodes.Status201Created, ToResponse(entity));
    }

    private async Task<IActionResult> UpdateStatusCoreAsync(
        Guid contractId,
        Guid? addendumId,
        Guid attachmentId,
        Guid annotationId,
        UpdateAnnotationStatusRequest request,
        CancellationToken ct)
    {
        var actorId = GetActorId();
        if (actorId is null) return Forbid();

        if (!Enum.TryParse<AnnotationStatus>(request.Status, ignoreCase: true, out var nextStatus))
            return BadRequest(new { message = "Trạng thái không hợp lệ (chỉ hỗ trợ Open hoặc Resolved)." });

        var entity = await _db.AttachmentAnnotations
            .FirstOrDefaultAsync(
                x => x.Id == annotationId && x.AttachmentId == attachmentId && x.ContractId == contractId && x.AddendumId == addendumId,
                ct);
        if (entity is null) return NotFound(new { message = "Không tìm thấy ghi chú." });

        if (!await CanAccessAsync(contractId, addendumId, actorId.Value, ct))
            return Forbid();

        entity.Status = nextStatus;
        entity.UpdatedBy = actorId.Value;
        entity.UpdatedAt = DateTimeOffset.UtcNow;

        if (nextStatus == AnnotationStatus.Resolved)
        {
            entity.ResolvedByUserId = actorId.Value;
            entity.ResolvedByName = await ResolveDisplayNameAsync(actorId.Value, ct);
            entity.ResolvedAt = DateTimeOffset.UtcNow;
        }
        else
        {
            entity.ResolvedByUserId = null;
            entity.ResolvedByName = null;
            entity.ResolvedAt = null;
        }

        await _db.SaveChangesAsync(ct);
        return Ok(ToResponse(entity));
    }

    private async Task<IActionResult> DeleteCoreAsync(
        Guid contractId,
        Guid? addendumId,
        Guid attachmentId,
        Guid annotationId,
        CancellationToken ct)
    {
        var actorId = GetActorId();
        if (actorId is null) return Forbid();

        var entity = await _db.AttachmentAnnotations
            .FirstOrDefaultAsync(
                x => x.Id == annotationId && x.AttachmentId == attachmentId && x.ContractId == contractId && x.AddendumId == addendumId,
                ct);
        if (entity is null) return NotFound(new { message = "Không tìm thấy ghi chú." });

        if (entity.AuthorUserId != actorId.Value && !User.IsInRole("ADMIN"))
            return Forbid();

        _db.AttachmentAnnotations.Remove(entity);
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    private Guid? GetActorId()
    {
        var value = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return Guid.TryParse(value, out var id) ? id : null;
    }

    private async Task<bool> CanAccessAsync(Guid contractId, Guid? addendumId, Guid actorId, CancellationToken ct)
    {
        if (User.IsInRole("ADMIN") || User.IsInRole("MANAGER")) return true;

        var contractOwner = await _db.Contracts.AsNoTracking()
            .Where(x => x.Id == contractId)
            .Select(x => (Guid?)x.OwnerUserId)
            .FirstOrDefaultAsync(ct);
        if (contractOwner == actorId) return true;

        if (addendumId.HasValue)
        {
            var addendumOwner = await _db.ContractAddenda.AsNoTracking()
                .Where(x => x.Id == addendumId.Value && x.ContractId == contractId)
                .Select(x => (Guid?)x.OwnerUserId)
                .FirstOrDefaultAsync(ct);
            if (addendumOwner == actorId) return true;

            return await _db.WorkflowStepInstances.AsNoTracking().AnyAsync(
                step => step.AssigneeUserId == actorId
                        && step.Instance!.EntityType == WorkflowEntityType.Addendum
                        && step.Instance.EntityId == addendumId.Value,
                ct);
        }

        return await _db.WorkflowStepInstances.AsNoTracking().AnyAsync(
            step => step.AssigneeUserId == actorId
                    && step.Instance!.EntityType == WorkflowEntityType.Contract
                    && step.Instance.EntityId == contractId,
            ct);
    }

    private async Task<string> ResolveDisplayNameAsync(Guid userId, CancellationToken ct)
    {
        var user = await _db.Users.AsNoTracking()
            .Where(x => x.Id == userId)
            .Select(x => new { x.FullName, x.Username })
            .FirstOrDefaultAsync(ct);
        if (!string.IsNullOrWhiteSpace(user?.FullName)) return user.FullName;
        if (!string.IsNullOrWhiteSpace(user?.Username)) return user.Username;
        return User.FindFirstValue("name") ?? User.Identity?.Name ?? "Người dùng";
    }

    private static AttachmentAnnotationResponse ToResponse(AttachmentAnnotation x) => new(
        x.Id,
        x.AttachmentId,
        x.ContractId,
        x.AddendumId,
        x.WorkflowInstanceId,
        x.PageNumber,
        x.PosX,
        x.PosY,
        x.Width,
        x.Height,
        x.Content,
        x.Status.ToString(),
        x.AuthorUserId,
        x.AuthorName,
        x.ResolvedByUserId,
        x.ResolvedByName,
        x.ResolvedAt,
        x.CreatedAt);
}

public sealed record CreateAttachmentAnnotationRequest(
    int PageNumber,
    decimal PosX,
    decimal PosY,
    decimal? Width,
    decimal? Height,
    string Content,
    Guid? WorkflowInstanceId);

public sealed record UpdateAnnotationStatusRequest(string Status);

public sealed record AttachmentAnnotationResponse(
    Guid Id,
    Guid AttachmentId,
    Guid ContractId,
    Guid? AddendumId,
    Guid? WorkflowInstanceId,
    int PageNumber,
    decimal PosX,
    decimal PosY,
    decimal? Width,
    decimal? Height,
    string Content,
    string Status,
    Guid AuthorUserId,
    string AuthorName,
    Guid? ResolvedByUserId,
    string? ResolvedByName,
    DateTimeOffset? ResolvedAt,
    DateTimeOffset CreatedAt);
