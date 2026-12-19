using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Qtkd.BuildingBlocks.Common;
using Qtkd.BuildingBlocks.Scheduling;
using Qtkd.Modules.Pricing.DTOs;
using Qtkd.Modules.Pricing.Entities;
using Qtkd.Modules.Pricing.Services;

namespace Qtkd.Modules.Pricing.Controllers;

[ApiController]
[Route("api/v1/pricing")]
[Route("api/pricing")]
[Tags("Pricing")]
public class PricingController : ControllerBase
{
    private readonly IPricingService _pricingService;
    private readonly IDailyStatusTransitionHandler? _statusTransitionHandler;

    public PricingController(
        IPricingService pricingService,
        IDailyStatusTransitionHandler? statusTransitionHandler = null)
    {
        _pricingService = pricingService;
        _statusTransitionHandler = statusTransitionHandler;
    }

    [HttpGet("info")]
    public IActionResult GetModuleInfo()
    {
        return Ok(new
        {
            Module = "Pricing",
            Status = "Active",
            Description = "Quản lý bảng giá, versioning, chống chồng hiệu lực (PRC-01..06) và job nền theo ngày (TASK-69, TASK-76)",
            Endpoints = new[]
            {
                "/api/v1/pricing/catalog",
                "/api/v1/pricing",
                "/api/v1/pricing/{id}",
                "/api/v1/pricing/{id}/versions",
                "/api/v1/pricing/check-overlap"
            }
        });
    }

    [HttpGet("catalog")]
    [ProducesResponseType(typeof(PricingCatalogDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetCatalog(CancellationToken ct)
    {
        return Ok(await _pricingService.GetCatalogAsync(ct));
    }

    [HttpGet]
    [ProducesResponseType(typeof(PagedResult<PriceListDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetPaged(
        [FromQuery] Guid? contractId,
        [FromQuery] PriceListStatus? status,
        [FromQuery] string? keyword,
        [FromQuery] int pageIndex = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
    {
        var query = new GetPriceListsQuery(contractId, status, keyword, pageIndex, pageSize);
        return Ok(await _pricingService.GetPagedAsync(query, ct));
    }

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(PriceListDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById([FromRoute] Guid id, CancellationToken ct)
    {
        return Ok(await _pricingService.GetByIdAsync(id, ct));
    }

    [HttpPost]
    [Authorize]
    [ProducesResponseType(typeof(PriceListDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create([FromBody] CreatePriceListRequest request, CancellationToken ct)
    {
        var created = await _pricingService.CreateAsync(request, GetActorName(), ct);
        return CreatedAtAction(nameof(GetById), new { id = created.Id }, created);
    }

    [HttpPut("{id:guid}")]
    [Authorize]
    [ProducesResponseType(typeof(PriceListDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Update(
        [FromRoute] Guid id,
        [FromBody] UpdatePriceListRequest request,
        CancellationToken ct)
    {
        return Ok(await _pricingService.UpdateAsync(id, request, GetActorName(), ct));
    }

    [HttpDelete("{id:guid}")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete([FromRoute] Guid id, CancellationToken ct)
    {
        await _pricingService.DeleteAsync(id, ct);
        return NoContent();
    }

    [HttpGet("{id:guid}/versions")]
    [ProducesResponseType(typeof(IReadOnlyList<PriceListDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetVersions([FromRoute] Guid id, CancellationToken ct)
    {
        return Ok(await _pricingService.GetVersionsAsync(id, ct));
    }

    [HttpPost("{id:guid}/versions")]
    [Authorize]
    [ProducesResponseType(typeof(PriceListDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CreateNewVersion(
        [FromRoute] Guid id,
        [FromBody] CreatePriceListVersionRequest? request,
        CancellationToken ct)
    {
        var created = await _pricingService.CreateNewVersionAsync(
            id,
            request ?? new CreatePriceListVersionRequest(null, null, null, null),
            GetActorName(),
            ct);
        return CreatedAtAction(nameof(GetById), new { id = created.Id }, created);
    }

    [HttpGet("check-overlap")]
    [ProducesResponseType(typeof(PriceListOverlapResult), StatusCodes.Status200OK)]
    public async Task<IActionResult> CheckOverlap(
        [FromQuery] Guid contractId,
        [FromQuery] string serviceCategory,
        [FromQuery] DateOnly validFrom,
        [FromQuery] DateOnly validTo,
        [FromQuery] Guid? excludeId = null,
        CancellationToken ct = default)
    {
        IReadOnlyCollection<Guid>? excludeChainIds = null;
        if (excludeId.HasValue)
        {
            try
            {
                var versions = await _pricingService.GetVersionsAsync(excludeId.Value, ct);
                excludeChainIds = versions.Select(v => v.Id).ToList();
            }
            catch
            {
                excludeChainIds = null;
            }
        }

        return Ok(await _pricingService.CheckOverlapAsync(
            contractId,
            serviceCategory,
            validFrom,
            validTo,
            excludeId,
            excludeChainIds,
            ct));
    }

    [HttpPost("{id:guid}/submit")]
    [Authorize]
    [ProducesResponseType(typeof(PriceListDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Submit([FromRoute] Guid id, CancellationToken ct)
    {
        return Ok(await _pricingService.SubmitAsync(id, GetActorName(), ct));
    }

    [HttpPost("{id:guid}/approve")]
    [Authorize]
    [ProducesResponseType(typeof(PriceListDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Approve([FromRoute] Guid id, CancellationToken ct)
    {
        return Ok(await _pricingService.ApproveAsync(id, GetActorName(), ct));
    }

    [HttpPost("{id:guid}/reject")]
    [Authorize]
    [ProducesResponseType(typeof(PriceListDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Reject(
        [FromRoute] Guid id,
        [FromBody] RejectPriceListRequest request,
        CancellationToken ct)
    {
        return Ok(await _pricingService.RejectAsync(id, request.Reason, GetActorName(), ct));
    }

    [HttpPost("jobs/run-daily-transitions")]
    [Authorize]
    public async Task<IActionResult> RunDailyTransitions([FromQuery] DateOnly? effectiveDate = null, CancellationToken ct = default)
    {
        if (_statusTransitionHandler is null)
        {
            return Ok(new { UpdatedCount = 0 });
        }

        var date = effectiveDate ?? DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7));
        var updated = await _statusTransitionHandler.ExecuteAsync(date, ct);
        return Ok(new { EffectiveDate = date, UpdatedCount = updated });
    }

    private string? GetActorName()
    {
        return User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? User.FindFirstValue("sub")
            ?? User.FindFirstValue(ClaimTypes.Name);
    }
}
