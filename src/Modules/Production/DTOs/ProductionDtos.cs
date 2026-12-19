using System.ComponentModel.DataAnnotations;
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

public class SaveProductionRecordRequest
{
    public Guid ContractId { get; set; }
    public Guid ServiceCatalogItemId { get; set; }
    public Guid UnitOfMeasureId { get; set; }
    public DateOnly OccurredOn { get; set; }
    public decimal Quantity { get; set; }
    [MaxLength(1000)] public string Note { get; set; } = "";
}

public record ProductionRecordDto(Guid Id, Guid ContractId, Guid ServiceCatalogItemId,
    string ServiceCode, Guid UnitOfMeasureId, string Unit, DateOnly OccurredOn, decimal Quantity, string Note);
public record ProductionTotalDto(Guid ServiceCatalogItemId, string ServiceCode,
    Guid UnitOfMeasureId, string Unit, decimal Quantity);

public sealed record ProductionCsvRowErrorDto(
    int LineNumber,
    string Field,
    string Message);

public sealed record ImportProductionCsvResultDto(
    int TotalRows,
    int ImportedCount,
    IReadOnlyList<ProductionRecordDto> Records);
