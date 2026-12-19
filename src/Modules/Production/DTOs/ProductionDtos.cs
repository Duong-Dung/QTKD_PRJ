using Qtkd.Modules.Production.Entities;

namespace Qtkd.Modules.Production.DTOs;

public sealed record CreateBillingPeriodRequest(
    Guid ContractId,
    string? PeriodCode,
    string Name,
    DateOnly FromDate,
    DateOnly ToDate);

public sealed record UnlockBillingPeriodRequest(string Reason);

public sealed record BillingPeriodUnlockLogDto(
    Guid Id,
    Guid UnlockedByUserId,
    string UnlockedByName,
    DateTimeOffset UnlockedAt,
    string Reason);

public sealed record BillingPeriodDto(
    Guid Id,
    Guid ContractId,
    string PeriodCode,
    string Name,
    DateOnly FromDate,
    DateOnly ToDate,
    BillingPeriodStatus Status,
    string StatusName,
    bool IsLocked,
    DateTimeOffset? ClosedAt,
    string? ClosedByName,
    DateTimeOffset CreatedAt,
    IReadOnlyList<BillingPeriodUnlockLogDto> UnlockLogs);

public sealed record BillingPeriodOverlapResult(
    bool HasOverlap,
    string? Message,
    IReadOnlyList<BillingPeriodDto> ConflictingPeriods);
