using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Contracts.Accountants;
using Qtkd.Modules.Contracts.DTOs;

namespace Qtkd.Modules.Contracts.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/contracts/{contractId:guid}/accountant")]
[Tags("Contracts")]
public class ContractAccountantsController(ContractAccountantService service) : ControllerBase
{
    [HttpPut]
    public async Task<ActionResult<ContractAccountantDto>> Assign(Guid contractId,
        AssignContractAccountantRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub"), out var actorId))
            throw new UnauthorizedException();
        return Ok(await service.AssignAsync(actorId, contractId, request, HttpContext.TraceIdentifier, ct));
    }
}
