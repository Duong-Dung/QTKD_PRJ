using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Qtkd.BuildingBlocks.Common;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.BuildingBlocks.Scheduling;
using Qtkd.Modules.Contracts.DTOs;
using Qtkd.Modules.Contracts.Services;

namespace Qtkd.Modules.Contracts.Controllers;

[ApiController]
[Route("api/v1/contracts")]
[Route("api/contracts")]
[Tags("Contracts")]
public class ContractsController : ControllerBase
{
    private readonly IContractService _contractService;
    private readonly IAddendumService _addendumService;
    private readonly IEnumerable<IDailyStatusTransitionHandler> _transitionHandlers;

    public ContractsController(
        IContractService contractService,
        IAddendumService addendumService,
        IEnumerable<IDailyStatusTransitionHandler>? transitionHandlers = null)
    {
        _contractService = contractService;
        _addendumService = addendumService;
        _transitionHandlers = transitionHandlers ?? [];
    }

    /// <summary>
    /// TASK-31: Tìm kiếm, lọc và phân trang hợp đồng.
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(PagedResult<ContractDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> GetPaged([FromQuery] GetContractsQuery query, CancellationToken ct)
    {
        var result = await _contractService.GetPagedAsync(query, ct);
        return Ok(result);
    }

    /// <summary>
    /// Khởi tạo hợp đồng mới ở trạng thái Draft (TASK-27 - CTR-01)
    /// </summary>
    [HttpPost]
    [ProducesResponseType(typeof(ContractDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create([FromBody] CreateContractRequest request, CancellationToken ct)
    {
        var actorId = TryGetCurrentUserId();
        if (actorId.HasValue && (ShouldEnforceOwnership() || !request.OwnerUserId.HasValue))
        {
            request.OwnerUserId = actorId;
        }

        var created = await _contractService.CreateDraftAsync(request, ct);
        return CreatedAtAction(nameof(GetById), new { id = created.Id }, created);
    }

    /// <summary>
    /// TASK-31: Lấy chi tiết thông tin hợp đồng theo ID
    /// </summary>
    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(ContractDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById([FromRoute] Guid id, CancellationToken ct)
    {
        var contract = await _contractService.GetByIdAsync(id, ct);
        return Ok(contract);
    }

    /// <summary>
    /// TASK-61: Cập nhật hợp đồng (chỉ cho phép khi Draft hoặc RevisionRequested - CTR-01, CTR-04, CTR-07).
    /// </summary>
    [HttpPut("{id:guid}")]
    [ProducesResponseType(typeof(ContractDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Update(
        [FromRoute] Guid id,
        [FromBody] UpdateContractRequest request,
        CancellationToken ct)
    {
        var actorId = TryGetCurrentUserId();
        var updated = await _contractService.UpdateAsync(id, request, actorId, ct, ShouldEnforceOwnership());
        return Ok(updated);
    }

    /// <summary>
    /// TASK-61: Xóa hợp đồng nháp (chặn xóa hợp đồng Active theo CTR-06).
    /// </summary>
    [HttpDelete("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete([FromRoute] Guid id, CancellationToken ct)
    {
        var actorId = TryGetCurrentUserId();
        await _contractService.DeleteAsync(id, actorId, ct, ShouldEnforceOwnership());
        return NoContent();
    }

    /// <summary>
    /// TASK-47: Gửi duyệt hợp đồng, kiểm tra điều kiện CTR-02 và khởi tạo luồng Workflow.
    /// </summary>
    [HttpPost("{id:guid}/submit")]
    [ProducesResponseType(typeof(ContractSubmitResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Submit(
        [FromRoute] Guid id,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] SubmitContractRequest? request = null,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        var actorId = TryGetCurrentUserId();
        if (actorId.HasValue && request != null)
        {
            request.ActorUserId = null;
        }

        var result = await _contractService.SubmitAsync(
            id, request, actorId, idempotencyKey, ct, ShouldEnforceOwnership());
        return Ok(result);
    }

    /// <summary>
    /// TASK-105: Gia hạn hợp đồng (Approved, Active hoặc Expired).
    /// </summary>
    [HttpPost("{id:guid}/extend")]
    [ProducesResponseType(typeof(ContractDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Extend(
        [FromRoute] Guid id,
        [FromBody] ExtendContractRequest request,
        CancellationToken ct)
    {
        var actorId = TryGetCurrentUserId();
        var updated = await _contractService.ExtendAsync(id, request, actorId, ct, ShouldEnforceOwnership());
        return Ok(updated);
    }

    /// <summary>
    /// TASK-105: Hủy hợp đồng với lý do bắt buộc (CTR-06).
    /// </summary>
    [HttpPost("{id:guid}/cancel")]
    [ProducesResponseType(typeof(ContractDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Cancel(
        [FromRoute] Guid id,
        [FromBody] CancelContractRequest request,
        CancellationToken ct)
    {
        var actorId = TryGetCurrentUserId();
        var updated = await _contractService.CancelAsync(id, request, actorId, ct, ShouldEnforceOwnership());
        return Ok(updated);
    }

    /// <summary>
    /// TASK-105 &amp; TASK-107: Kích hoạt thủ công job chuyển trạng thái hợp đồng và áp dụng phụ lục theo ngày.
    /// </summary>
    [HttpPost("jobs/run-daily-transitions")]
    public async Task<IActionResult> RunDailyTransitions([FromQuery] DateOnly? effectiveDate = null, CancellationToken ct = default)
    {
        var handler = _transitionHandlers.FirstOrDefault(h => h.JobName == "ContractAndAddendumDailyStatusTransition");
        if (handler is null)
        {
            return Ok(new { UpdatedCount = 0 });
        }

        var date = effectiveDate ?? DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7));
        var updated = await handler.ExecuteAsync(date, ct);
        return Ok(new { EffectiveDate = date, UpdatedCount = updated });
    }

    /// <summary>
    /// TASK-64: Lấy danh sách phụ lục của hợp đồng.
    /// </summary>
    [HttpGet("{contractId:guid}/addenda")]
    [ProducesResponseType(typeof(IReadOnlyList<ContractAddendumDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetAddenda([FromRoute] Guid contractId, CancellationToken ct)
    {
        var addenda = await _addendumService.GetByContractIdAsync(contractId, ct);
        return Ok(addenda);
    }

    /// <summary>
    /// TASK-64: Lấy chi tiết một phụ lục của hợp đồng.
    /// </summary>
    [HttpGet("{contractId:guid}/addenda/{addendumId:guid}")]
    [ProducesResponseType(typeof(ContractAddendumDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetAddendumById(
        [FromRoute] Guid contractId,
        [FromRoute] Guid addendumId,
        CancellationToken ct)
    {
        var addendum = await _addendumService.GetByIdAsync(contractId, addendumId, ct);
        return Ok(addendum);
    }

    /// <summary>
    /// TASK-64: Tạo mới phụ lục hợp đồng (chỉ cho hợp đồng Approved hoặc Active - CTR-07).
    /// </summary>
    [HttpPost("{contractId:guid}/addenda")]
    [ProducesResponseType(typeof(ContractAddendumDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> CreateAddendum(
        [FromRoute] Guid contractId,
        [FromBody] CreateAddendumRequest request,
        CancellationToken ct)
    {
        var actorId = TryGetCurrentUserId();
        if (actorId.HasValue && (ShouldEnforceOwnership() || !request.OwnerUserId.HasValue))
        {
            request.OwnerUserId = actorId;
        }

        var created = await _addendumService.CreateAsync(contractId, request, actorId, ct, ShouldEnforceOwnership());
        return CreatedAtAction(nameof(GetAddendumById), new { contractId, addendumId = created.Id }, created);
    }

    /// <summary>
    /// TASK-64: Cập nhật phụ lục hợp đồng khi đang ở Draft hoặc RevisionRequested.
    /// </summary>
    [HttpPut("{contractId:guid}/addenda/{addendumId:guid}")]
    [ProducesResponseType(typeof(ContractAddendumDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> UpdateAddendum(
        [FromRoute] Guid contractId,
        [FromRoute] Guid addendumId,
        [FromBody] UpdateAddendumRequest request,
        CancellationToken ct)
    {
        var actorId = TryGetCurrentUserId();
        var updated = await _addendumService.UpdateAsync(
            contractId, addendumId, request, actorId, ct, ShouldEnforceOwnership());
        return Ok(updated);
    }

    /// <summary>
    /// TASK-64: Xóa phụ lục hợp đồng ở trạng thái Draft.
    /// </summary>
    [HttpDelete("{contractId:guid}/addenda/{addendumId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> DeleteAddendum(
        [FromRoute] Guid contractId,
        [FromRoute] Guid addendumId,
        CancellationToken ct)
    {
        var actorId = TryGetCurrentUserId();
        await _addendumService.DeleteAsync(contractId, addendumId, actorId, ct, ShouldEnforceOwnership());
        return NoContent();
    }

    /// <summary>
    /// TASK-64: Gửi trình duyệt phụ lục hợp đồng qua Workflow.
    /// </summary>
    [HttpPost("{contractId:guid}/addenda/{addendumId:guid}/submit")]
    [ProducesResponseType(typeof(ContractAddendumDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> SubmitAddendum(
        [FromRoute] Guid contractId,
        [FromRoute] Guid addendumId,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] SubmitContractRequest? request = null,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        var actorId = TryGetCurrentUserId();
        if (actorId.HasValue && request != null)
        {
            request.ActorUserId = null;
        }

        var submitted = await _addendumService.SubmitAsync(
            contractId, addendumId, request, actorId, idempotencyKey, ct, ShouldEnforceOwnership());
        return Ok(submitted);
    }

    /// <summary>
    /// TASK-66: Lấy điều khoản hiệu lực tổng hợp của hợp đồng sau khi áp dụng các phụ lục nối tiếp.
    /// </summary>
    [HttpGet("{contractId:guid}/effective-terms")]
    [ProducesResponseType(typeof(EffectiveContractTermsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetEffectiveTerms([FromRoute] Guid contractId, CancellationToken ct)
    {
        var terms = await _addendumService.GetEffectiveTermsAsync(contractId, ct);
        return Ok(terms);
    }

    /// <summary>
    /// Thông tin phân hệ hợp đồng
    /// </summary>
    [HttpGet("info")]
    public IActionResult GetModuleInfo()
    {
        return Ok(new
        {
            Module = "Contracts",
            Status = "Active",
            Description = "Quản lý hợp đồng, phụ lục, tệp đính kèm và Contract State Machine (CTR-01..07)",
            Endpoints = new[]
            {
                "POST /api/v1/contracts",
                "PUT /api/v1/contracts/{id}",
                "DELETE /api/v1/contracts/{id}",
                "POST /api/v1/contracts/{id}/submit",
                "GET /api/v1/contracts/{id}",
                "GET /api/v1/contracts/{id}/addenda",
                "GET /api/v1/contracts/{id}/addenda/{addendumId}",
                "POST /api/v1/contracts/{id}/addenda",
                "PUT /api/v1/contracts/{id}/addenda/{addendumId}",
                "DELETE /api/v1/contracts/{id}/addenda/{addendumId}",
                "POST /api/v1/contracts/{id}/addenda/{addendumId}/submit",
                "GET /api/v1/contracts/{id}/effective-terms",
                "GET /api/v1/contracts?keyword=&status=&pageIndex=&pageSize=",
                "GET /api/v1/contracts/info"
            }
        });
    }

    private Guid? TryGetCurrentUserId()
    {
        if (User?.Identity?.IsAuthenticated != true)
        {
            return null;
        }

        var userIdClaim = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!Guid.TryParse(userIdClaim, out var userId) || userId == Guid.Empty)
        {
            throw new UnauthorizedException("Mã định danh người dùng trong Token không hợp lệ.");
        }

        return userId;
    }

    private bool ShouldEnforceOwnership() =>
        User?.Identity?.IsAuthenticated == true
        && !User.IsInRole("ADMIN")
        && !User.IsInRole("MANAGER");
}
