using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using Qtkd.BuildingBlocks.Contracts;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.BuildingBlocks.Outbox;
using Qtkd.Modules.ESign.DTOs;
using Qtkd.Modules.ESign.Entities;
using Qtkd.Modules.ESign.Persistence;

namespace Qtkd.Modules.ESign.Services;

public interface IESignService
{
    Task<EsignSessionDto> SendForSigningAsync(SendESignRequest request, Guid actorUserId, CancellationToken ct = default);
    Task<EsignSessionDto> RetrySigningAsync(Guid sessionId, RetryESignRequest? request, Guid actorUserId, CancellationToken ct = default);
    Task<IReadOnlyList<EsignSessionDto>> GetSessionsByDocumentAsync(Guid documentId, string documentType = "PaymentStatement", CancellationToken ct = default);
    Task<EsignSessionDto> GetSessionByIdAsync(Guid sessionId, CancellationToken ct = default);
    Task<ESignWebhookResultDto> ProcessWebhookAsync(string rawBody, string? signatureHeader, CancellationToken ct = default);
    Task<ESignWebhookResultDto> SimulateCallbackAsync(Guid sessionId, SimulateESignCallbackRequest request, Guid actorUserId, CancellationToken ct = default);
    Task DispatchPendingSessionAsync(Guid sessionId, CancellationToken ct = default);
}

public sealed class ESignService(
    ESignDbContext dbContext,
    IPaymentSigningLookupService paymentLookup,
    ISimulatedESignProvider provider,
    IOptions<ESignOptions> options,
    TimeProvider clock,
    ILogger<ESignService> logger,
    IOutboxPublisher? outboxPublisher = null) : IESignService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<EsignSessionDto> SendForSigningAsync(
        SendESignRequest request,
        Guid actorUserId,
        CancellationToken ct = default)
    {
        if (request.DocumentId == Guid.Empty)
        {
            throw new ValidationAppException(nameof(request.DocumentId), "Mã hồ sơ (DocumentId) không được để trống.");
        }

        var documentType = string.IsNullOrWhiteSpace(request.DocumentType)
            ? "PaymentStatement"
            : request.DocumentType.Trim();

        if (!string.Equals(documentType, "PaymentStatement", StringComparison.OrdinalIgnoreCase))
        {
            throw new ValidationAppException(nameof(request.DocumentType), "Hiện tại chỉ hỗ trợ gửi ký điện tử cho Bảng thanh toán (PaymentStatement).");
        }

        ValidateSignerInfo(request.SignerName, request.SignerEmail);

        // PAY-06: Chỉ gửi ký khi bảng thanh toán đã Approved nội bộ
        var payment = await paymentLookup.GetPaymentForSigningAsync(request.DocumentId, ct)
            ?? throw new NotFoundException("Bảng thanh toán", request.DocumentId);

        if (!string.Equals(payment.Status, "Approved", StringComparison.OrdinalIgnoreCase))
        {
            throw new ConflictException(
                $"PAY-06: Bảng thanh toán '{payment.StatementNumber}' đang ở trạng thái '{payment.Status}'. Chỉ được gửi ký điện tử khi bảng thanh toán đã được duyệt nội bộ (Approved).");
        }

        var existingSessions = await dbContext.Sessions
            .Where(s => s.DocumentType == "PaymentStatement" && s.DocumentId == payment.Id)
            .OrderByDescending(s => s.AttemptNumber)
            .ToListAsync(ct);

        if (existingSessions.Any(s => s.Status == EsignSessionStatus.Signed))
        {
            throw new ConflictException($"Bảng thanh toán '{payment.StatementNumber}' đã được ký điện tử thành công trước đó.");
        }

        if (existingSessions.Any(s => s.Status is EsignSessionStatus.Pending or EsignSessionStatus.Signing))
        {
            throw new ConflictException($"Bảng thanh toán '{payment.StatementNumber}' đang có phiên ký chờ xử lý. Không thể tạo trùng phiên ký.");
        }

        var nextAttempt = existingSessions.Count == 0 ? 1 : existingSessions.Max(s => s.AttemptNumber) + 1;
        var previousId = existingSessions.FirstOrDefault()?.Id;

        return await CreateAndDispatchSessionAsync(
            payment,
            request.SignerName.Trim(),
            request.SignerEmail.Trim(),
            string.IsNullOrWhiteSpace(request.CallbackUrl) ? options.Value.DefaultCallbackUrl : request.CallbackUrl.Trim(),
            nextAttempt,
            previousId,
            actorUserId,
            ct);
    }

    public async Task<EsignSessionDto> RetrySigningAsync(
        Guid sessionId,
        RetryESignRequest? request,
        Guid actorUserId,
        CancellationToken ct = default)
    {
        var previous = await dbContext.Sessions
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == sessionId, ct)
            ?? throw new NotFoundException("Phiên ký điện tử", sessionId);

        if (previous.Status is not (EsignSessionStatus.Failed or EsignSessionStatus.Cancelled))
        {
            throw new ConflictException(
                $"Chỉ được thử ký lại khi phiên ký ở trạng thái Failed hoặc Cancelled. Trạng thái hiện tại: {previous.Status}.");
        }

        var payment = await paymentLookup.GetPaymentForSigningAsync(previous.DocumentId, ct)
            ?? throw new NotFoundException("Bảng thanh toán", previous.DocumentId);

        if (!string.Equals(payment.Status, "Approved", StringComparison.OrdinalIgnoreCase))
        {
            throw new ConflictException(
                $"PAY-06: Bảng thanh toán '{payment.StatementNumber}' hiện ở trạng thái '{payment.Status}', không đủ điều kiện gửi ký lại.");
        }

        var existingSessions = await dbContext.Sessions
            .AsNoTracking()
            .Where(s => s.DocumentType == previous.DocumentType && s.DocumentId == previous.DocumentId)
            .ToListAsync(ct);

        if (existingSessions.Any(s => s.Status is EsignSessionStatus.Pending or EsignSessionStatus.Signing or EsignSessionStatus.Signed))
        {
            throw new ConflictException("Hồ sơ đã có phiên ký mới đang chờ xử lý hoặc đã hoàn tất ký.");
        }

        var signerName = string.IsNullOrWhiteSpace(request?.SignerName) ? previous.SignerName : request.SignerName.Trim();
        var signerEmail = string.IsNullOrWhiteSpace(request?.SignerEmail) ? previous.SignerEmail : request.SignerEmail.Trim();
        var callbackUrl = string.IsNullOrWhiteSpace(request?.CallbackUrl) ? previous.CallbackUrl : request.CallbackUrl.Trim();
        ValidateSignerInfo(signerName, signerEmail);

        var nextAttempt = existingSessions.Max(s => s.AttemptNumber) + 1;

        return await CreateAndDispatchSessionAsync(
            payment,
            signerName,
            signerEmail,
            callbackUrl,
            nextAttempt,
            previous.Id,
            actorUserId,
            ct);
    }

    public async Task<IReadOnlyList<EsignSessionDto>> GetSessionsByDocumentAsync(
        Guid documentId,
        string documentType = "PaymentStatement",
        CancellationToken ct = default)
    {
        if (documentId == Guid.Empty)
        {
            throw new ValidationAppException(nameof(documentId), "DocumentId không được để trống.");
        }

        var normalizedType = string.IsNullOrWhiteSpace(documentType) ? "PaymentStatement" : documentType.Trim();
        var sessions = await dbContext.Sessions
            .AsNoTracking()
            .Where(s => s.DocumentId == documentId && s.DocumentType == normalizedType)
            .OrderByDescending(s => s.AttemptNumber)
            .ThenByDescending(s => s.CreatedAt)
            .ToListAsync(ct);

        return sessions.Select(MapToDto).ToArray();
    }

    public async Task<EsignSessionDto> GetSessionByIdAsync(Guid sessionId, CancellationToken ct = default)
    {
        var session = await dbContext.Sessions
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == sessionId, ct)
            ?? throw new NotFoundException("Phiên ký điện tử", sessionId);

        return MapToDto(session);
    }

    public async Task DispatchPendingSessionAsync(Guid sessionId, CancellationToken ct = default)
    {
        var session = await dbContext.Sessions.FirstOrDefaultAsync(s => s.Id == sessionId, ct);
        if (session is null)
        {
            return;
        }

        // Idempotent: nếu phiên đã chuyển khỏi Pending (ví dụ đã Signing/Signed/Failed/Cancelled), không gửi trùng.
        if (session.Status != EsignSessionStatus.Pending)
        {
            return;
        }

        var result = await provider.SendAsync(new ProviderDispatchRequest(
            session.Id,
            session.DocumentCode,
            session.DocumentHash,
            session.SignerName,
            session.SignerEmail,
            session.CallbackUrl), ct);

        session.ProviderSessionId = result.ProviderSessionId;
        session.ProviderName = result.ProviderName;
        session.Status = EsignSessionStatus.Signing;
        session.SentAt = result.DispatchedAt.ToUniversalTime();
        session.UpdatedAt = clock.GetUtcNow().ToUniversalTime();
        await dbContext.SaveChangesAsync(ct);
    }

    public async Task<ESignWebhookResultDto> ProcessWebhookAsync(
        string rawBody,
        string? signatureHeader,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(rawBody))
        {
            throw new ValidationAppException("body", "Nội dung webhook không được để trống.");
        }

        // TASK-97: Xác thực chữ ký HMAC-SHA256 trước khi xử lý bất kỳ dữ liệu nào
        if (!ESignHmacSigner.VerifySignature(rawBody, signatureHeader, options.Value.WebhookSecret))
        {
            throw new UnauthorizedException("Chữ ký HMAC webhook (X-ESign-Signature) không hợp lệ hoặc bị thiếu.");
        }

        ESignWebhookPayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<ESignWebhookPayload>(rawBody, JsonOptions);
        }
        catch (JsonException)
        {
            throw new ValidationAppException("body", "Payload JSON của webhook ký điện tử không đúng định dạng.");
        }

        if (payload is null || string.IsNullOrWhiteSpace(payload.EventId))
        {
            throw new ValidationAppException("eventId", "Webhook bắt buộc phải có EventId để đảm bảo idempotency (APR-06).");
        }

        var eventId = payload.EventId.Trim();

        // APR-06 & PAY-07: Idempotent callback — nếu EventId đã từng được xử lý, trả 200 OK không sửa dữ liệu
        var existingLog = await dbContext.WebhookLogs
            .AsNoTracking()
            .FirstOrDefaultAsync(l => l.EventId == eventId, ct);
        if (existingLog is not null)
        {
            var currentSession = await dbContext.Sessions
                .AsNoTracking()
                .FirstOrDefaultAsync(s => s.Id == existingLog.SessionId, ct);

            return new ESignWebhookResultDto(
                existingLog.SessionId,
                eventId,
                currentSession?.Status.ToString() ?? existingLog.ReportedStatus,
                IsDuplicate: true,
                Message: $"Callback EventId '{eventId}' đã được xử lý trước đó (idempotent replay).");
        }

        if (!TryParseWebhookStatus(payload.Status, out var targetStatus))
        {
            throw new ValidationAppException(
                "status",
                $"Trạng thái webhook '{payload.Status}' không hợp lệ. Chỉ chấp nhận: Signed, Failed, Cancelled.");
        }

        if (targetStatus is EsignSessionStatus.Failed or EsignSessionStatus.Cancelled
            && string.IsNullOrWhiteSpace(payload.Reason))
        {
            throw new ValidationAppException(
                "reason",
                $"Webhook báo kết quả '{targetStatus}' bắt buộc kèm lý do (Reason).");
        }

        EsignSession? session = null;
        if (payload.SessionId.HasValue && payload.SessionId.Value != Guid.Empty)
        {
            session = await dbContext.Sessions.FirstOrDefaultAsync(s => s.Id == payload.SessionId.Value, ct);
        }
        else if (!string.IsNullOrWhiteSpace(payload.ProviderSessionId))
        {
            var provId = payload.ProviderSessionId.Trim();
            session = await dbContext.Sessions.FirstOrDefaultAsync(s => s.ProviderSessionId == provId, ct);
        }

        if (session is null)
        {
            throw new NotFoundException("Phiên ký điện tử", payload.SessionId?.ToString() ?? payload.ProviderSessionId ?? "unknown");
        }

        // Nếu phiên ký đã ở trạng thái kết thúc (Signed / Failed / Cancelled), không ghi đè làm hỏng dữ liệu (PAY-07)
        if (session.Status is EsignSessionStatus.Signed or EsignSessionStatus.Failed or EsignSessionStatus.Cancelled)
        {
            return new ESignWebhookResultDto(
                session.Id,
                eventId,
                session.Status.ToString(),
                IsDuplicate: true,
                Message: $"Phiên ký đã ở trạng thái kết thúc '{session.Status}', bỏ qua callback lặp lại để bảo toàn dữ liệu (PAY-07).");
        }

        var now = clock.GetUtcNow().ToUniversalTime();
        var logEntry = new EsignWebhookLog
        {
            Id = Guid.CreateVersion7(),
            EventId = eventId,
            SessionId = session.Id,
            ReportedStatus = targetStatus.ToString(),
            Reason = payload.Reason?.Trim(),
            PayloadJson = rawBody,
            ReceivedAt = now,
            CreatedAt = now
        };

        dbContext.WebhookLogs.Add(logEntry);

        session.Status = targetStatus;
        session.LastWebhookEventId = eventId;
        session.ProcessedWebhookCount += 1;
        session.UpdatedAt = now;

        if (targetStatus == EsignSessionStatus.Signed)
        {
            session.SignedAt = (payload.SignedAt ?? now).ToUniversalTime();
            session.FailureReason = null;
        }
        else
        {
            session.FailureReason = payload.Reason?.Trim();
        }

        try
        {
            await dbContext.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException pgEx
            && pgEx.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            // Tranh chấp callback gửi đồng thời cùng EventId -> trả idempotent 200 OK
            return new ESignWebhookResultDto(
                session.Id,
                eventId,
                session.Status.ToString(),
                IsDuplicate: true,
                Message: $"Callback đồng thời cùng EventId '{eventId}' đã được chống trùng thành công (APR-06).");
        }

        // Đồng bộ trạng thái Signed sang Bảng thanh toán và phát sự kiện Outbox (cho Notification TASK-102)
        if (targetStatus == EsignSessionStatus.Signed)
        {
            await paymentLookup.MarkSignedAsync(session.DocumentId, session.SignedAt ?? now, session.CreatedBy, ct);
        }

        if (outboxPublisher is not null)
        {
            var eventType = targetStatus switch
            {
                EsignSessionStatus.Signed => OutboxEventTypes.ESignSessionSigned,
                EsignSessionStatus.Failed => OutboxEventTypes.ESignSessionFailed,
                _ => OutboxEventTypes.ESignSessionCancelled
            };

            await outboxPublisher.EnqueueAsync(
                eventType,
                new
                {
                    sessionId = session.Id,
                    documentId = session.DocumentId,
                    documentType = session.DocumentType,
                    documentCode = session.DocumentCode,
                    status = session.Status.ToString(),
                    signedAt = session.SignedAt,
                    reason = session.FailureReason,
                    webhookEventId = eventId,
                    initiatedByUserId = session.CreatedBy
                },
                aggregateId: session.DocumentId,
                idempotencyKey: $"esign-outcome:{session.Id}:{eventId}",
                ct: ct);
        }

        return new ESignWebhookResultDto(
            session.Id,
            eventId,
            session.Status.ToString(),
            IsDuplicate: false,
            Message: $"Đã cập nhật kết quả ký điện tử sang trạng thái '{session.Status}'.");
    }

    public async Task<ESignWebhookResultDto> SimulateCallbackAsync(
        Guid sessionId,
        SimulateESignCallbackRequest request,
        Guid actorUserId,
        CancellationToken ct = default)
    {
        var session = await dbContext.Sessions
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == sessionId, ct)
            ?? throw new NotFoundException("Phiên ký điện tử", sessionId);

        var eventId = string.IsNullOrWhiteSpace(request.EventId)
            ? $"sim-{session.Id:N}-{Guid.NewGuid():N}"[..48]
            : request.EventId.Trim();

        var webhookPayload = new ESignWebhookPayload(
            EventId: eventId,
            SessionId: session.Id,
            ProviderSessionId: session.ProviderSessionId,
            Status: request.Status,
            SignedAt: string.Equals(request.Status, "Signed", StringComparison.OrdinalIgnoreCase)
                ? clock.GetUtcNow().ToUniversalTime()
                : null,
            Reason: request.Reason);

        var rawBody = JsonSerializer.Serialize(webhookPayload, JsonOptions);
        var signature = ESignHmacSigner.ComputeSignature(rawBody, options.Value.WebhookSecret);
        return await ProcessWebhookAsync(rawBody, signature, ct);
    }

    private async Task<EsignSessionDto> CreateAndDispatchSessionAsync(
        PaymentSigningInfoDto payment,
        string signerName,
        string signerEmail,
        string callbackUrl,
        int attemptNumber,
        Guid? previousSessionId,
        Guid actorUserId,
        CancellationToken ct)
    {
        var now = clock.GetUtcNow().ToUniversalTime();
        var docHash = ComputeSha256Hex(payment.DocumentHashPayload);

        var session = new EsignSession
        {
            Id = Guid.CreateVersion7(),
            DocumentId = payment.Id,
            DocumentType = "PaymentStatement",
            DocumentCode = payment.StatementNumber,
            DocumentHash = docHash,
            ProviderName = options.Value.ProviderName,
            SignerName = signerName,
            SignerEmail = signerEmail,
            CallbackUrl = callbackUrl,
            Status = EsignSessionStatus.Pending,
            AttemptNumber = attemptNumber,
            PreviousSessionId = previousSessionId,
            CreatedAt = now,
            CreatedBy = actorUserId == Guid.Empty ? null : actorUserId
        };

        dbContext.Sessions.Add(session);
        await dbContext.SaveChangesAsync(ct);

        // Thử gửi sang dịch vụ ký mô phỏng; nếu đang lỗi tạm thời (APR-07) thì đẩy vào Outbox để worker retry tự động!
        try
        {
            await DispatchPendingSessionAsync(session.Id, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(
                ex,
                "Gửi phiên ký {SessionId} ({DocumentCode}) thất bại tạm thời — đưa vào Outbox để retry tự động (APR-07).",
                session.Id,
                session.DocumentCode);

            if (outboxPublisher is not null)
            {
                await outboxPublisher.EnqueueAsync(
                    OutboxEventTypes.ESignSessionRequested,
                    new { sessionId = session.Id, documentId = session.DocumentId, documentCode = session.DocumentCode },
                    aggregateId: session.Id,
                    idempotencyKey: $"esign-dispatch:{session.Id}",
                    ct: ct);
            }
        }

        var refreshed = await dbContext.Sessions.AsNoTracking().SingleAsync(s => s.Id == session.Id, ct);
        return MapToDto(refreshed);
    }

    private static void ValidateSignerInfo(string signerName, string signerEmail)
    {
        if (string.IsNullOrWhiteSpace(signerName) || signerName.Trim().Length > 150)
        {
            throw new ValidationAppException(nameof(signerName), "Tên người ký không được để trống và tối đa 150 ký tự.");
        }

        if (string.IsNullOrWhiteSpace(signerEmail) || !signerEmail.Contains('@') || signerEmail.Trim().Length > 256)
        {
            throw new ValidationAppException(nameof(signerEmail), "Email người ký không hợp lệ.");
        }
    }

    private static bool TryParseWebhookStatus(string? raw, out EsignSessionStatus status)
    {
        status = default;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        if (string.Equals(raw.Trim(), "Signed", StringComparison.OrdinalIgnoreCase))
        {
            status = EsignSessionStatus.Signed;
            return true;
        }
        if (string.Equals(raw.Trim(), "Failed", StringComparison.OrdinalIgnoreCase))
        {
            status = EsignSessionStatus.Failed;
            return true;
        }
        if (string.Equals(raw.Trim(), "Cancelled", StringComparison.OrdinalIgnoreCase))
        {
            status = EsignSessionStatus.Cancelled;
            return true;
        }

        return false;
    }

    private static string ComputeSha256Hex(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexStringLower(bytes);
    }

    private static EsignSessionDto MapToDto(EsignSession s) => new(
        s.Id,
        s.DocumentId,
        s.DocumentType,
        s.DocumentCode,
        s.DocumentHash,
        s.ProviderSessionId,
        s.ProviderName,
        s.SignerName,
        s.SignerEmail,
        s.CallbackUrl,
        s.Status,
        s.Status.ToString(),
        s.AttemptNumber,
        s.PreviousSessionId,
        s.SentAt,
        s.SignedAt,
        s.FailureReason,
        s.LastWebhookEventId,
        s.ProcessedWebhookCount,
        s.CreatedAt,
        s.UpdatedAt);
}

/// <summary>
/// Outbox handler tự động gửi lại phiên ký đang ở trạng thái Pending khi dịch vụ ký phục hồi (TASK-99, APR-07).
/// </summary>
public sealed class ESignDispatchOutboxHandler(IESignService esignService) : IOutboxEventHandler
{
    public string EventType => OutboxEventTypes.ESignSessionRequested;

    public async Task HandleAsync(OutboxMessage message, CancellationToken ct = default)
    {
        using var doc = JsonDocument.Parse(message.Payload);
        if (doc.RootElement.TryGetProperty("sessionId", out var sessionIdProp)
            && Guid.TryParse(sessionIdProp.GetString(), out var sessionId))
        {
            await esignService.DispatchPendingSessionAsync(sessionId, ct);
        }
    }
}
