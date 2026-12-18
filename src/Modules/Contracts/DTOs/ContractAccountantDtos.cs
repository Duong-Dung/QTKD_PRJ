namespace Qtkd.Modules.Contracts.DTOs;

public class AssignContractAccountantRequest
{
    public Guid PaymentOwnerUserId { get; set; }
}

public record ContractAccountantDto(Guid ContractId, Guid PaymentOwnerUserId,
    Guid? AssignedBy, DateTimeOffset? AssignedAt);
