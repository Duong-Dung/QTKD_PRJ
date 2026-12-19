using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Production.DTOs;
using Qtkd.Modules.Production.Services;

namespace Qtkd.Modules.Production.Controllers;

[ApiController]
[Route("api/v1/production")]
[Route("api/production")]
[Tags("Production")]
public class ProductionController : ControllerBase
{
    private readonly IProductionPeriodService _periodService;

    public ProductionController(IProductionPeriodService periodService)
    {
        _periodService = periodService;
    }

    [HttpGet("info")]
    public IActionResult GetModuleInfo()
    {
        return Ok(new
        {
            Module = "Production",
            Status = "Active",
            Description = "Quản lý kỳ thanh toán, chốt kỳ và nhật ký mở khóa (TASK-81, TASK-82, TASK-83)",
            Endpoints = new[]
            {
                "/api/v1/production/periods",
                "/api/v1/production/periods/check-overlap",
                "/api/v1/production/periods/{id}/close",
                "/api/v1/production/periods/{id}/unlock"
            }
        });
    }

    [HttpGet("periods")]
    [ProducesResponseType(typeof(IReadOnlyList<BillingPeriodDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetPeriods([FromQuery] Guid contractId, CancellationToken ct)
    {
        return Ok(await _periodService.GetByContractAsync(contractId, ct));
    }

    [HttpGet("periods/{id:guid}")]
    [ProducesResponseType(typeof(BillingPeriodDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetPeriodById([FromRoute] Guid id, CancellationToken ct)
    {
        return Ok(await _periodService.GetByIdAsync(id, ct));
    }

    [HttpGet("periods/check-overlap")]
    [ProducesResponseType(typeof(BillingPeriodOverlapResult), StatusCodes.Status200OK)]
    public async Task<IActionResult> CheckOverlap(
        [FromQuery] Guid contractId,
        [FromQuery] DateOnly fromDate,
        [FromQuery] DateOnly toDate,
        [FromQuery] Guid? excludeId = null,
        CancellationToken ct = default)
    {
        return Ok(await _periodService.CheckOverlapAsync(contractId, fromDate, toDate, excludeId, ct));
    }

    [HttpPost("periods")]
    [Authorize]
    [ProducesResponseType(typeof(BillingPeriodDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CreatePeriod([FromBody] CreateBillingPeriodRequest request, CancellationToken ct)
    {
        EnsureCanManageProduction();
        var created = await _periodService.CreateAsync(request, GetActorName(), ct);
        return CreatedAtAction(nameof(GetPeriodById), new { id = created.Id }, created);
    }

    [HttpPost("periods/{id:guid}/close")]
    [Authorize]
    [ProducesResponseType(typeof(BillingPeriodDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ClosePeriod([FromRoute] Guid id, CancellationToken ct)
    {
        EnsureCanManageProduction();
        return Ok(await _periodService.CloseAsync(id, GetActorId(), GetActorName(), ct));
    }

    [HttpPost("periods/{id:guid}/unlock")]
    [Authorize]
    [ProducesResponseType(typeof(BillingPeriodDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UnlockPeriod(
        [FromRoute] Guid id,
        [FromBody] UnlockBillingPeriodRequest request,
        CancellationToken ct)
    {
        EnsureCanUnlockProduction();
        var actorId = GetActorId() ?? Guid.Empty;
        var actorName = GetActorName() ?? "Người dùng";
        return Ok(await _periodService.UnlockAsync(id, request.Reason, actorId, actorName, ct));
    }

    private void EnsureCanManageProduction()
    {
        if (User.IsInRole("ADMIN") || HasPermission("production.manage"))
        {
            return;
        }

        var deptCode = User.FindFirstValue("department_code");
        if (string.Equals(deptCode, "KT", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        throw new ForbiddenException("Chỉ phòng Khai thác hoặc quản trị viên mới có quyền quản lý kỳ sản lượng.");
    }

    private void EnsureCanUnlockProduction()
    {
        if (User.IsInRole("ADMIN") || HasPermission("production.unlock"))
        {
            return;
        }

        throw new ForbiddenException("Bạn cần quyền 'production.unlock' để mở khóa kỳ thanh toán đã chốt.");
    }

    private bool HasPermission(string permission)
    {
        return User.Claims.Any(c =>
            c.Type == "permission"
            && string.Equals(c.Value, permission, StringComparison.OrdinalIgnoreCase));
    }

    private Guid? GetActorId()
    {
        var raw = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return Guid.TryParse(raw, out var id) ? id : null;
    }

    private string? GetActorName()
    {
        return User.FindFirstValue(ClaimTypes.GivenName)
            ?? User.FindFirstValue(ClaimTypes.Name);
    }
}
