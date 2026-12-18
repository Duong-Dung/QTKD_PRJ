using System.ComponentModel.DataAnnotations;

namespace Qtkd.Modules.Production.DTOs;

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
