using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Production.DTOs;
using Qtkd.Modules.Production.Services;

namespace Qtkd.Modules.Production.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/production/records")]
[Tags("Production")]
public class ProductionRecordsController(ProductionService service) : ControllerBase
{
    private Guid ActorId => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? User.FindFirstValue("sub"), out var id) ? id : throw new UnauthorizedException();

    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<ProductionRecordDto>>> List(
        [FromQuery] Guid contractId, [FromQuery] DateOnly from, [FromQuery] DateOnly to, CancellationToken ct) =>
        Ok(await service.ListAsync(ActorId, contractId, from, to, ct));

    [HttpGet("totals")]
    public async Task<ActionResult<IReadOnlyList<ProductionTotalDto>>> Totals(
        [FromQuery] Guid contractId, [FromQuery] DateOnly from, [FromQuery] DateOnly to, CancellationToken ct) =>
        Ok(await service.TotalsAsync(ActorId, contractId, from, to, ct));

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ProductionRecordDto>> Get(Guid id, CancellationToken ct) =>
        Ok(await service.GetAsync(ActorId, id, ct));

    [HttpPost]
    public async Task<ActionResult<ProductionRecordDto>> Create(SaveProductionRecordRequest request, CancellationToken ct)
    {
        var result = await service.SaveAsync(ActorId, null, request, ct);
        return CreatedAtAction(nameof(Get), new { id = result.Id }, result);
    }

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<ProductionRecordDto>> Update(Guid id, SaveProductionRecordRequest request, CancellationToken ct) =>
        Ok(await service.SaveAsync(ActorId, id, request, ct));

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await service.DeleteAsync(ActorId, id, ct);
        return NoContent();
    }
}
