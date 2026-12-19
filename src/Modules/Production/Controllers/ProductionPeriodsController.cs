using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Production.DTOs;
using Qtkd.Modules.Production.Periods;

namespace Qtkd.Modules.Production.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/production/contracts/{contractId:guid}/periods")]
[Tags("Production")]
public class ProductionPeriodsController(ProductionPeriodService service) : ControllerBase
{
    private Guid ActorId => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? User.FindFirstValue("sub"), out var id) ? id : throw new UnauthorizedException();

    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<ProductionPeriodDto>>> List(Guid contractId, CancellationToken ct) =>
        Ok(await service.ListAsync(ActorId, contractId, ct));

    [HttpPost]
    public async Task<ActionResult<ProductionPeriodDto>> Create(Guid contractId,
        CreateProductionPeriodRequest request, CancellationToken ct)
    {
        var period = await service.CreateAsync(ActorId, contractId, request, ct);
        return CreatedAtAction(nameof(List), new { contractId }, period);
    }

    [HttpPost("{periodId:guid}/close")]
    public async Task<ActionResult<ProductionPeriodDto>> Close(Guid contractId, Guid periodId, CancellationToken ct) =>
        Ok(await service.CloseAsync(ActorId, contractId, periodId, ct));

    [HttpPost("{periodId:guid}/unlock")]
    public async Task<ActionResult<ProductionPeriodDto>> Unlock(Guid contractId, Guid periodId,
        UnlockProductionPeriodRequest request, CancellationToken ct) =>
        Ok(await service.UnlockAsync(ActorId, contractId, periodId, request, ct));
}
