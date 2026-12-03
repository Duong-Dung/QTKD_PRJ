using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using System.Security.Claims;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Workflow.DTOs;
using Qtkd.Modules.Workflow.Services;

namespace Qtkd.Modules.Workflow.Controllers;

[ApiController]
[Route("api/v1/workflow")]
[Tags("Workflow")]
public class WorkflowController(WorkflowConfigurationService configurations) : ControllerBase
{
    [Authorize(Policy = "WorkflowConfigure")]
    [HttpGet("definitions")]
    [ProducesResponseType(typeof(IReadOnlyList<WorkflowDefinitionDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> List(CancellationToken ct) => Ok(await configurations.ListAsync(ct));

    [Authorize(Policy = "WorkflowConfigure")]
    [HttpGet("definitions/{id:guid}")]
    [ProducesResponseType(typeof(WorkflowDefinitionDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetDefinition(Guid id, CancellationToken ct) => Ok(await configurations.GetAsync(id, ct));

    [Authorize(Policy = "WorkflowConfigure")]
    [HttpPost("definitions")]
    [ProducesResponseType(typeof(WorkflowDefinitionDto), StatusCodes.Status201Created)]
    public async Task<IActionResult> Create(WorkflowDefinitionRequest request, CancellationToken ct)
    {
        var result = await configurations.SaveAsync(null, request, ActorId(), ct);
        return CreatedAtAction(nameof(GetDefinition), new { id = result.Id }, result);
    }

    [Authorize(Policy = "WorkflowConfigure")]
    [HttpPut("definitions/{id:guid}")]
    [ProducesResponseType(typeof(WorkflowDefinitionDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Update(Guid id, WorkflowDefinitionRequest request, CancellationToken ct) =>
        Ok(await configurations.SaveAsync(id, request, ActorId(), ct));

    [Authorize(Policy = "WorkflowConfigure")]
    [HttpGet("count-assignees")]
    public async Task<IActionResult> CountAssignees([FromQuery] AssigneeCountQuery query, CancellationToken ct) =>
        Ok(new { count = await configurations.CountAsync(query, ct) });

    private Guid ActorId() => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub"), out var id)
        ? id : throw new UnauthorizedException();

    [HttpGet("info")]
    public IActionResult GetModuleInfo()
    {
        return Ok(new
        {
            Module = "Workflow",
            Status = "Active",
            Description = "API cấu hình quy trình phê duyệt và phiên bản (TASK-43)",
            Endpoints = new[]
            {
                "GET /api/v1/workflow/info",
                "GET /api/v1/workflow/definitions",
                "GET /api/v1/workflow/definitions/{id}",
                "POST /api/v1/workflow/definitions",
                "PUT /api/v1/workflow/definitions/{id}",
                "GET /api/v1/workflow/count-assignees"
            }
        });
    }
}
