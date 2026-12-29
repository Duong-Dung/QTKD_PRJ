using Qtkd.Modules.ESign.Entities;

namespace Qtkd.Modules.ESign.DTOs;

public sealed record SendESignRequest(
    Guid DocumentId,
    string? DocumentType,
    string SignerName,
    string SignerEmail,
    string? CallbackUrl = null);

public sealed record RetryESignRequest(
    string? SignerName = null,
    string? SignerEmail = null,
    string? CallbackUrl = null);

public sealed record ESignWebhookPayload(
    string EventId,
    Guid? SessionId,
    string? ProviderSessionId,
    string Status,
    DateTimeOffset? SignedAt = null,
    string? Reason = null);

public sealed record SimulateESignCallbackRequest(
    string Status,
    string? Reason = null,
    string? EventId = null);

public sealed record EsignSessionDto(
    Guid Id,
    Guid DocumentId,
    string DocumentType,
    string DocumentCode,
    string DocumentHash,
    string? ProviderSessionId,
    string ProviderName,
    string SignerName,
    string SignerEmail,
    string CallbackUrl,
    EsignSessionStatus Status,
    string StatusName,
    int AttemptNumber,
    Guid? PreviousSessionId,
    DateTimeOffset? SentAt,
    DateTimeOffset? SignedAt,
    string? FailureReason,
    string? LastWebhookEventId,
    int ProcessedWebhookCount,
    DateTimeOffset CreatedAt,
    DateTimeOffset? UpdatedAt);

public sealed record ESignWebhookResultDto(
    Guid SessionId,
    string EventId,
    string SessionStatus,
    bool IsDuplicate,
    string Message);
