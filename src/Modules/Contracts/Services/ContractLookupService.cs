using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Contracts;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Contracts.Persistence;

namespace Qtkd.Modules.Contracts.Services;

public sealed class ContractLookupService : IContractLookupService
{
    private readonly ContractsDbContext _dbContext;

    public ContractLookupService(ContractsDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<ContractLookupDto?> GetByIdAsync(Guid contractId, CancellationToken ct = default)
    {
        var contract = await _dbContext.Contracts
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == contractId, ct);

        if (contract is null)
        {
            return null;
        }

        return new ContractLookupDto(
            contract.Id,
            contract.Code,
            contract.CustomerId,
            contract.Title,
            contract.EffectiveFrom,
            contract.EffectiveTo,
            contract.Status.ToString(),
            contract.Status is ContractStatus.Approved or ContractStatus.Active,
            contract.OwnerUserId,
            contract.PaymentOwnerUserId);
    }
}
