using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.ESign.DTOs;
using Qtkd.Modules.ESign.Services;

namespace Qtkd.Modules.ESign.Controllers;

/// <summary>
/// API Ký điện tử mô phỏng, Webhook HMAC bất đồng bộ và Thử ký lại (TASK-96, TASK-97).
/// </summary>
[ApiController]
[Route("api/v1/esign")]
[Tags("ESign")]
public class ESignController(
    IESignService esignService,
    ISimulatedESignProvider simulatedProvider) : ControllerBase
{
    private Guid GetActorId()
    {
        var raw = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return Guid.TryParse(raw, out var id) ? id : throw new UnauthorizedException();
    }

    [HttpGet("info")]
    [AllowAnonymous]
    public IActionResult GetModuleInfo()
    {
        return Ok(new
        {
            Module = "ESign",
            Status = simulatedProvider.IsTemporarilyUnavailable ? "Degraded (Simulated Outage)" : "Active",
            Description = "Dịch vụ mô phỏng ký điện tử, webhook HMAC bất đồng bộ và Outbox retry (TASK-96, TASK-97, TASK-99)",
            Endpoints = new[]
            {
                "POST /api/v1/esign/sessions",
                "GET /api/v1/esign/sessions/{id}",
                "GET /api/v1/esign/documents/{documentId}/sessions",
                "POST /api/v1/esign/sessions/{id}/retry",
                "POST /api/v1/esign/webhook",
                "POST /api/v1/esign/sessions/{id}/simulate-callback"
            }
        });
    }

    /// <summary>
    /// TASK-96: Gửi bảng thanh toán đã Approved nội bộ sang dịch vụ ký điện tử mô phỏng (PAY-06).
    /// </summary>
    [HttpPost("sessions")]
    [Authorize]
    [ProducesResponseType(typeof(EsignSessionDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<EsignSessionDto>> SendForSigning(
        [FromBody] SendESignRequest request,
        CancellationToken ct)
    {
        var created = await esignService.SendForSigningAsync(request, GetActorId(), ct);
        return CreatedAtAction(nameof(GetSessionById), new { id = created.Id }, created);
    }

    /// <summary>
    /// Lấy chi tiết một phiên ký điện tử.
    /// </summary>
    [HttpGet("sessions/{id:guid}")]
    [Authorize]
    [ProducesResponseType(typeof(EsignSessionDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<EsignSessionDto>> GetSessionById(Guid id, CancellationToken ct)
    {
        return Ok(await esignService.GetSessionByIdAsync(id, ct));
    }

    /// <summary>
    /// Lấy danh sách lịch sử phiên ký của một Bảng thanh toán (mới nhất trước).
    /// </summary>
    [HttpGet("documents/{documentId:guid}/sessions")]
    [Authorize]
    [ProducesResponseType(typeof(IReadOnlyList<EsignSessionDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<EsignSessionDto>>> GetByDocument(
        Guid documentId,
        [FromQuery] string documentType = "PaymentStatement",
        CancellationToken ct = default)
    {
        return Ok(await esignService.GetSessionsByDocumentAsync(documentId, documentType, ct));
    }

    /// <summary>
    /// TASK-97: Thử ký lại khi phiên ký bị Failed hoặc Cancelled.
    /// </summary>
    [HttpPost("sessions/{id:guid}/retry")]
    [Authorize]
    [ProducesResponseType(typeof(EsignSessionDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<EsignSessionDto>> RetrySigning(
        Guid id,
        [FromBody] RetryESignRequest? request,
        CancellationToken ct)
    {
        var retried = await esignService.RetrySigningAsync(id, request, GetActorId(), ct);
        return CreatedAtAction(nameof(GetSessionById), new { id = retried.Id }, retried);
    }

    /// <summary>
    /// TASK-97: Webhook nhận kết quả ký bất đồng bộ (Signed/Failed/Cancelled),
    /// xác thực chữ ký HMAC-SHA256 trong header <c>X-ESign-Signature</c> và chống callback trùng (APR-06, PAY-07).
    /// </summary>
    [HttpPost("webhook")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(ESignWebhookResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<ESignWebhookResultDto>> ReceiveWebhook(CancellationToken ct)
    {
        using var reader = new StreamReader(Request.Body, Encoding.UTF8);
        var rawBody = await reader.ReadToEndAsync(ct);
        var signature = Request.Headers[ESignHmacSigner.SignatureHeaderName].FirstOrDefault();

        var result = await esignService.ProcessWebhookAsync(rawBody, signature, ct);
        return Ok(result);
    }

    /// <summary>
    /// Hỗ trợ demo & kiểm thử: mô phỏng nhà cung cấp ký điện tử gửi webhook có ký HMAC thật về hệ thống.
    /// </summary>
    [HttpPost("sessions/{id:guid}/simulate-callback")]
    [Authorize]
    [ProducesResponseType(typeof(ESignWebhookResultDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<ESignWebhookResultDto>> SimulateCallback(
        Guid id,
        [FromBody] SimulateESignCallbackRequest request,
        CancellationToken ct)
    {
        var result = await esignService.SimulateCallbackAsync(id, request, GetActorId(), ct);
        return Ok(result);
    }
}
