using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Qtkd.Modules.Workflow.Services;

namespace Qtkd.Modules.Workflow.Controllers;

[ApiController]
[Route("api/v1/workflow")]
[Tags("Workflow")]
public class WorkflowController : ControllerBase
{
    private readonly IWorkflowTimelineService _timelineService;

    public WorkflowController(IWorkflowTimelineService timelineService)
    {
        _timelineService = timelineService;
    }

    /// <summary>
    /// TASK-59: Lấy tiến độ phê duyệt của hồ sơ gồm 3 nhóm bước (đã xong, đang xử lý, còn lại).
    /// </summary>
    [HttpGet("{entityType}/{id:guid}/timeline")]
    [ProducesResponseType(typeof(WorkflowTimelineDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> GetTimeline(
        [FromRoute] string entityType,
        [FromRoute] Guid id,
        CancellationToken ct)
    {
        var timeline = await _timelineService.GetTimelineAsync(entityType, id, ct);
        return Ok(timeline);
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
                "/api/v1/workflow/submit",
                "/api/v1/workflow/inbox",
                "/api/v1/workflow/{id}/approve",
                "/api/v1/workflow/{id}/reject",
                "/api/v1/workflow/{entityType}/{id}/timeline"
            }
        });
    }
}
