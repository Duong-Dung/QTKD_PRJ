using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.BuildingBlocks.Common;
using Qtkd.Modules.Workflow.Authorization;
using Qtkd.Modules.Workflow.DTOs;
using Qtkd.Modules.Workflow.Services;
using Qtkd.Modules.Workflow.Entities;

namespace Qtkd.Modules.Workflow.Controllers;

[ApiController]
[Route("api/v1/workflow")]
[Tags("Workflow")]
public class WorkflowController : ControllerBase
{
    private readonly IWorkflowTimelineService _timelineService;
    private readonly WorkflowConfigurationService _configurations;
    private readonly WorkflowInboxService _inbox;
    private readonly WorkflowDecisionService _decisions;

    public WorkflowController(
        IWorkflowTimelineService timelineService,
        WorkflowConfigurationService configurations,
        WorkflowInboxService inbox,
        WorkflowDecisionService decisions)
    {
        _timelineService = timelineService;
        _configurations = configurations;
        _inbox = inbox;
        _decisions = decisions;
    }

    [Authorize(Policy = WorkflowStepAssigneeHandler.PolicyName)]
    [HttpPost("{id:guid}/approve")]
    [ProducesResponseType(typeof(WorkflowDecisionResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Approve(Guid id, WorkflowDecisionRequest request, CancellationToken ct) =>
        Ok(await _decisions.DecideAsync(id, ActorId(), WorkflowAction.Approve, request, ct));

    [Authorize(Policy = WorkflowStepAssigneeHandler.PolicyName)]
    [HttpPost("{id:guid}/reject")]
    [ProducesResponseType(typeof(WorkflowDecisionResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Reject(Guid id, WorkflowDecisionRequest request, CancellationToken ct) =>
        Ok(await _decisions.DecideAsync(id, ActorId(), WorkflowAction.Reject, request, ct));

    [Authorize(Policy = WorkflowStepAssigneeHandler.PolicyName)]
    [HttpPost("{id:guid}/request-revision")]
    [ProducesResponseType(typeof(WorkflowDecisionResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RequestRevision(Guid id, WorkflowDecisionRequest request, CancellationToken ct) =>
        Ok(await _decisions.DecideAsync(id, ActorId(), WorkflowAction.RequestRevision, request, ct));

    /// <summary>Current pending assignments or completed decisions for the active JWT user; no admin bypass.</summary>
    [Authorize]
    [HttpGet("inbox")]
    [ProducesResponseType(typeof(PagedResult<WorkflowInboxItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Inbox([FromQuery] WorkflowInboxQuery query, CancellationToken ct)
    {
        var actorId = ActorId();
        if (Request.Query.ContainsKey("userId") || Request.Query.ContainsKey("assigneeUserId"))
            throw new ValidationAppException("userId", "Inbox chỉ dùng người đăng nhập từ JWT; không nhận userId/assigneeUserId từ client.");
        return Ok(await _inbox.GetAsync(actorId, query, ct));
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

    /// <summary>
    /// Lấy toàn bộ lịch sử thao tác duyệt qua tất cả các vòng trình duyệt của hồ sơ.
    /// </summary>
    [HttpGet("{entityType}/{id:guid}/history")]
    [ProducesResponseType(typeof(IReadOnlyList<WorkflowHistoryItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> GetHistory(
        [FromRoute] string entityType,
        [FromRoute] Guid id,
        CancellationToken ct)
    {
        var history = await _timelineService.GetHistoryAsync(entityType, id, ct);
        return Ok(history);
    }

    [Authorize(Policy = "WorkflowConfigure")]
    [HttpGet("definitions")]
    [ProducesResponseType(typeof(IReadOnlyList<WorkflowDefinitionDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> List(CancellationToken ct) => Ok(await _configurations.ListAsync(ct));

    [Authorize(Policy = "WorkflowConfigure")]
    [HttpGet("definitions/{id:guid}")]
    [ProducesResponseType(typeof(WorkflowDefinitionDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetDefinition(Guid id, CancellationToken ct) => Ok(await _configurations.GetAsync(id, ct));

    [Authorize(Policy = "WorkflowConfigure")]
    [HttpPost("definitions")]
    [ProducesResponseType(typeof(WorkflowDefinitionDto), StatusCodes.Status201Created)]
    public async Task<IActionResult> Create(WorkflowDefinitionRequest request, CancellationToken ct)
    {
        var result = await _configurations.SaveAsync(null, request, ActorId(), ct);
        return CreatedAtAction(nameof(GetDefinition), new { id = result.Id }, result);
    }

    [Authorize(Policy = "WorkflowConfigure")]
    [HttpPut("definitions/{id:guid}")]
    [ProducesResponseType(typeof(WorkflowDefinitionDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Update(Guid id, WorkflowDefinitionRequest request, CancellationToken ct) =>
        Ok(await _configurations.SaveAsync(id, request, ActorId(), ct));

    [Authorize(Policy = "WorkflowConfigure")]
    [HttpGet("count-assignees")]
    public async Task<IActionResult> CountAssignees([FromQuery] AssigneeCountQuery query, CancellationToken ct) =>
        Ok(new { count = await _configurations.CountAsync(query, ct) });

    private Guid ActorId() => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub"), out var id) && id != Guid.Empty
        ? id : throw new UnauthorizedException();

    [HttpGet("info")]
    public IActionResult GetModuleInfo()
    {
        return Ok(new
        {
            Module = "Workflow",
            Status = "Active",
            Description = "API cấu hình/tiến độ Workflow; gửi duyệt qua IWorkflowSubmissionClient từ module nghiệp vụ (TASK-46)",
            Endpoints = new[]
            {
                "GET /api/v1/workflow/info",
                "GET /api/v1/workflow/inbox",
                "POST /api/v1/workflow/{id}/approve",
                "POST /api/v1/workflow/{id}/reject",
                "POST /api/v1/workflow/{id}/request-revision",
                "GET /api/v1/workflow/{entityType}/{id}/timeline",
                "GET /api/v1/workflow/{entityType}/{id}/history",
                "GET /api/v1/workflow/definitions",
                "GET /api/v1/workflow/definitions/{id}",
                "POST /api/v1/workflow/definitions",
                "PUT /api/v1/workflow/definitions/{id}",
                "GET /api/v1/workflow/count-assignees"
            }
        });
    }
}
