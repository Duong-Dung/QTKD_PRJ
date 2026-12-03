using Qtkd.Modules.Contracts.DTOs;

namespace Qtkd.Modules.Contracts.Services;

public interface IAddendumService
{
    Task<IReadOnlyList<ContractAddendumDto>> GetByContractIdAsync(Guid contractId, CancellationToken ct = default);

    Task<ContractAddendumDto> GetByIdAsync(Guid contractId, Guid addendumId, CancellationToken ct = default);

    Task<ContractAddendumDto> CreateAsync(
        Guid contractId,
        CreateAddendumRequest request,
        Guid? actorUserId = null,
        CancellationToken ct = default,
        bool enforceOwnership = false);

    Task<ContractAddendumDto> UpdateAsync(
        Guid contractId,
        Guid addendumId,
        UpdateAddendumRequest request,
        Guid? actorUserId = null,
        CancellationToken ct = default,
        bool enforceOwnership = false);

    Task DeleteAsync(
        Guid contractId,
        Guid addendumId,
        Guid? actorUserId = null,
        CancellationToken ct = default,
        bool enforceOwnership = false);

    Task<ContractAddendumDto> SubmitAsync(
        Guid contractId,
        Guid addendumId,
        SubmitContractRequest? request = null,
        Guid? actorUserId = null,
        string? idempotencyKey = null,
        CancellationToken ct = default,
        bool enforceOwnership = false);

    Task<EffectiveContractTermsDto> GetEffectiveTermsAsync(Guid contractId, CancellationToken ct = default);
}
