using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Qtkd.BuildingBlocks.Contracts;

namespace Qtkd.Modules.Workflow.Controllers;

public sealed record WorkflowDecisionRequest(string? Comment);
public sealed record WorkflowRejectRequest(string Reason);

[ApiController]
[Route("api/v1/workflow")]
[Route("api/workflow")]
[Tags("Workflow")]
public class WorkflowController : ControllerBase
{
    private readonly IModuleWorkflowService _workflowService;

    public WorkflowController(IModuleWorkflowService workflowService)
    {
        _workflowService = workflowService;
    }

    [HttpGet("info")]
    public IActionResult GetModuleInfo()
    {
        return Ok(new
        {
            Module = "Workflow",
            Status = "Active",
            Description = "Engine quy trình phê duyệt data-driven, chống double submit và race condition (APR-01..07)",
            Endpoints = new[]
            {
                "/api/v1/workflow/timeline",
                "/api/v1/workflow/instances/{id}/approve",
                "/api/v1/workflow/instances/{id}/reject"
            }
        });
    }

    [HttpGet("timeline")]
    [ProducesResponseType(typeof(WorkflowTimelineDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetTimeline(
        [FromQuery] string entityType,
        [FromQuery] Guid entityId,
        CancellationToken ct)
    {
        var timeline = await _workflowService.GetTimelineAsync(entityType, entityId, ct);
        if (timeline is null)
        {
            return NotFound();
        }
        return Ok(timeline);
    }

    [HttpPost("instances/{id:guid}/approve")]
    [Authorize]
    [ProducesResponseType(typeof(WorkflowTimelineDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Approve(
        [FromRoute] Guid id,
        [FromBody] WorkflowDecisionRequest? request,
        CancellationToken ct)
    {
        var actorId = GetActorId() ?? Guid.Empty;
        return Ok(await _workflowService.ApproveAsync(id, actorId, request?.Comment, ct));
    }

    [HttpPost("instances/{id:guid}/reject")]
    [Authorize]
    [ProducesResponseType(typeof(WorkflowTimelineDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Reject(
        [FromRoute] Guid id,
        [FromBody] WorkflowRejectRequest request,
        CancellationToken ct)
    {
        var actorId = GetActorId() ?? Guid.Empty;
        return Ok(await _workflowService.RejectAsync(id, actorId, request.Reason, ct));
    }

    private Guid? GetActorId()
    {
        var raw = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return Guid.TryParse(raw, out var id) ? id : null;
    }
}
