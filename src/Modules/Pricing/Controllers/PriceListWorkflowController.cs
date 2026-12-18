using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.BuildingBlocks.Workflow;
using Qtkd.Modules.Pricing.Workflow;

namespace Qtkd.Modules.Pricing.Controllers;

public class SubmitPriceListRequest { public string? Comment { get; set; } }

[ApiController]
[Authorize]
[Route("api/v1/pricing/price-lists/{id:guid}/submit")]
[Tags("Pricing")]
public class PriceListWorkflowController(PriceListWorkflowService service) : ControllerBase
{
    [HttpPost]
    public async Task<ActionResult<WorkflowSubmissionResult>> Submit(Guid id, SubmitPriceListRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub"), out var actorId))
            throw new UnauthorizedException();
        return Ok(await service.SubmitAsync(actorId, id, idempotencyKey, request.Comment, ct));
    }
}
