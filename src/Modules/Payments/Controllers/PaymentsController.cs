using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Payments.DTOs;
using Qtkd.Modules.Payments.Services;

namespace Qtkd.Modules.Payments.Controllers;

[ApiController]
[Route("api/v1/payments")]
[Route("api/payments")]
[Tags("Payments")]
public class PaymentsController : ControllerBase
{
    private readonly IPaymentStatementService _paymentService;

    public PaymentsController(IPaymentStatementService paymentService)
    {
        _paymentService = paymentService;
    }

    [HttpGet("info")]
    public IActionResult GetModuleInfo()
    {
        return Ok(new
        {
            Module = "Payments",
            Status = "Active",
            Description = "Quản lý bảng thanh toán, đối soát Khai thác, gửi duyệt Workflow và hủy bảng chưa duyệt (TASK-92, TASK-93)",
            Endpoints = new[]
            {
                "/api/v1/payments",
                "/api/v1/payments/preview",
                "/api/v1/payments/{id}",
                "/api/v1/payments/{id}/reconcile",
                "/api/v1/payments/{id}/submit",
                "/api/v1/payments/{id}/cancel"
            }
        });
    }

    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<PaymentStatementDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetByContract([FromQuery] Guid contractId, CancellationToken ct)
    {
        return Ok(await _paymentService.GetByContractAsync(contractId, ct));
    }

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(PaymentStatementDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById([FromRoute] Guid id, CancellationToken ct)
    {
        return Ok(await _paymentService.GetByIdAsync(id, ct));
    }

    [HttpPost("preview")]
    [Authorize]
    [ProducesResponseType(typeof(PaymentCalculationPreviewDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Preview([FromBody] CreatePaymentStatementRequest request, CancellationToken ct)
    {
        var actorId = GetActorId() ?? Guid.Empty;
        return Ok(await _paymentService.PreviewAsync(request.ContractId, request.PeriodId, actorId, ct));
    }

    [HttpPost]
    [Authorize]
    [ProducesResponseType(typeof(PaymentStatementDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create([FromBody] CreatePaymentStatementRequest request, CancellationToken ct)
    {
        var actorId = GetActorId() ?? Guid.Empty;
        var created = await _paymentService.CreateAsync(request, GetActorName(), ct, actorId);
        return CreatedAtAction(nameof(GetById), new { id = created.Id }, created);
    }

    [HttpPost("{id:guid}/reconcile")]
    [Authorize]
    [ProducesResponseType(typeof(PaymentStatementDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Reconcile(
        [FromRoute] Guid id,
        [FromBody] ReconcilePaymentStatementRequest request,
        CancellationToken ct)
    {
        EnsureCanReconcile();
        var actorId = GetActorId() ?? Guid.Empty;
        var actorName = GetActorName() ?? "Khai thác";
        return Ok(await _paymentService.ReconcileAsync(id, request.ConfirmationNote, actorId, actorName, ct));
    }

    [HttpPost("{id:guid}/submit")]
    [Authorize]
    [ProducesResponseType(typeof(PaymentStatementDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Submit(
        [FromRoute] Guid id,
        [FromBody] SubmitPaymentStatementRequest? request = null,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        var actorId = GetActorId() ?? Guid.Empty;
        return Ok(await _paymentService.SubmitAsync(id, actorId, idempotencyKey, request?.Comment, ct));
    }

    [HttpPost("{id:guid}/cancel")]
    [Authorize]
    [ProducesResponseType(typeof(PaymentStatementDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Cancel(
        [FromRoute] Guid id,
        [FromBody] CancelPaymentStatementRequest request,
        CancellationToken ct)
    {
        var actorId = GetActorId() ?? Guid.Empty;
        var actorName = GetActorName() ?? "Người dùng";
        return Ok(await _paymentService.CancelAsync(id, request.Reason, actorId, actorName, ct));
    }

    [HttpPost("{id:guid}/adjustments")]
    [Authorize]
    [ProducesResponseType(typeof(PaymentStatementDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CreateAdjustment(
        [FromRoute] Guid id,
        [FromBody] CreatePaymentAdjustmentRequest request,
        CancellationToken ct)
    {
        var actorId = GetActorId() ?? Guid.Empty;
        var actorName = GetActorName() ?? "Kế toán";
        var created = await _paymentService.CreateAdjustmentAsync(id, request, actorId, actorName, ct);
        return CreatedAtAction(nameof(GetById), new { id = created.Id }, created);
    }

    private void EnsureCanReconcile()
    {
        if (User.IsInRole("ADMIN") || HasPermission("payment.reconcile"))
        {
            return;
        }

        var deptCode = User.FindFirstValue("department_code");
        if (string.Equals(deptCode, "KT", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        throw new ForbiddenException("Chỉ phòng Khai thác (quyền payment.reconcile) hoặc quản trị viên mới được đối soát với khách hàng.");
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
