using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.BuildingBlocks.Workflow;
using Qtkd.Modules.Payments.Reconciliation;

namespace Qtkd.Modules.Payments.Controllers;

public sealed record ReconcilePaymentRequest(string? CustomerConfirmationNote);
public sealed record SubmitPaymentRequest(string? Comment);

[ApiController]
[Authorize]
[Route("api/v1/payments/workflow/{id:guid}")]
public sealed class PaymentReconciliationController(PaymentReconciliationService service) : ControllerBase
{
    private Guid Actor => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub"), out var id)
        ? id : throw new UnauthorizedException();

    [HttpPost("reconcile")]
    public async Task<IActionResult> Reconcile(Guid id, ReconcilePaymentRequest request, CancellationToken ct)
    {
        var proof = await service.ReconcileAsync(Actor, id, request.CustomerConfirmationNote, ct);
        return Ok(new { id, status = "Reconciled", proof.ReconciledBy, proof.ReconciledAt, proof.CustomerConfirmationNote });
    }

    [HttpPost("submit")]
    public async Task<ActionResult<WorkflowSubmissionResult>> Submit(Guid id, SubmitPaymentRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? key, CancellationToken ct) =>
        Ok(await service.SubmitAsync(Actor, id, key, request.Comment, ct));
}
