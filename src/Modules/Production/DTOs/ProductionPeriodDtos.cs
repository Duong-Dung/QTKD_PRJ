using System.ComponentModel.DataAnnotations;

namespace Qtkd.Modules.Production.DTOs;

public class CreateProductionPeriodRequest
{
    public DateOnly From { get; set; }
    public DateOnly To { get; set; }
}

public class UnlockProductionPeriodRequest
{
    [Required, MaxLength(1000)] public string Reason { get; set; } = "";
}

public record ProductionPeriodDto(Guid Id, Guid ContractId, DateOnly From, DateOnly To,
    string Status, Guid CreatedBy, DateTimeOffset CreatedAt, Guid? ClosedBy, DateTimeOffset? ClosedAt,
    Guid? UpdatedBy, DateTimeOffset? UpdatedAt);
