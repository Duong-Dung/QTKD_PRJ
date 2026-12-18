using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Audit.Entities;
using Qtkd.Modules.Contracts.DTOs;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Contracts.Persistence;

namespace Qtkd.Modules.Contracts.Accountants;

public class ContractAccountantService(ContractsDbContext contracts, ContractAccountantAccess access,
    IContractAccountantStore store, TimeProvider clock)
{
    private async Task<Contract> GetApprovedContractAsync(Guid contractId, CancellationToken ct)
    {
        var contract = await contracts.Contracts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == contractId, ct)
            ?? throw new NotFoundException("Hợp đồng", contractId);
        if (contract.Status is not (ContractStatus.Approved or ContractStatus.Active))
            throw new ConflictException("CONTRACT_NOT_APPROVED: Chỉ gán Kế toán cho hợp đồng Approved hoặc Active.");
        return contract;
    }

    public async Task<ContractAccountantDto> AssignAsync(Guid actorId, Guid contractId,
        AssignContractAccountantRequest request, string? correlationId = null, CancellationToken ct = default)
    {
        await access.EnsureCanAssignAsync(actorId, ct);
        if (contractId == Guid.Empty) throw new ValidationAppException("contractId", "Phải chọn hợp đồng.");
        if (request.PaymentOwnerUserId == Guid.Empty)
            throw new ValidationAppException("paymentOwnerUserId", "Phải chọn người phụ trách; không hỗ trợ gỡ người phụ trách.");
        await GetApprovedContractAsync(contractId, ct);
        await access.EnsureEligibleAccountantAsync(request.PaymentOwnerUserId, ct);
        await using var session = await store.AcquireAsync(contractId, ct);
        // Recheck under the assignment lease; the adapter must also enforce xmin at commit.
        var contract = await GetApprovedContractAsync(contractId, ct);
        await access.EnsureCanAssignAsync(actorId, ct);
        await access.EnsureEligibleAccountantAsync(request.PaymentOwnerUserId, ct);
        var before = await session.ReadAsync(ct);
        if (before.PaymentOwnerUserId == request.PaymentOwnerUserId)
            return new(contractId, request.PaymentOwnerUserId, before.AssignedBy, before.AssignedAt);

        var now = clock.GetUtcNow();
        var after = new ContractAccountantSnapshot(contractId, request.PaymentOwnerUserId, actorId, now);
        var audit = new AuditLog
        {
            EntityType = nameof(Contract), EntityId = contractId.ToString(), Action = "AssignAccountant",
            Actor = actorId.ToString(), Timestamp = now, CreatedAt = now,
            BeforeJson = JsonSerializer.Serialize(new { paymentOwnerUserId = before.PaymentOwnerUserId }),
            AfterJson = JsonSerializer.Serialize(new { paymentOwnerUserId = after.PaymentOwnerUserId }),
            CorrelationId = correlationId is { Length: <= 100 } ? correlationId : null
        };
        try { await session.SaveAsync(after, contract.RowVersion, audit, ct); }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("Hợp đồng đã thay đổi bởi yêu cầu khác. Vui lòng tải lại trước khi gán Kế toán.");
        }
        return new(contractId, request.PaymentOwnerUserId, actorId, now);
    }
}
