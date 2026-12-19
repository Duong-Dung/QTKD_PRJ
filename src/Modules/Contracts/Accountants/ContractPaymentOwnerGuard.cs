using Qtkd.BuildingBlocks.Exceptions;

namespace Qtkd.Modules.Contracts.Accountants;

public class ContractPaymentOwnerGuard(IContractAccountantStore store, ContractAccountantAccess access) : IContractPaymentOwnerGuard
{
    public async Task<IAsyncDisposable> AcquireForStatementAsync(Guid contractId, Guid actorId, CancellationToken ct = default)
    {
        if (contractId == Guid.Empty) throw new ValidationAppException("contractId", "Phải chọn hợp đồng.");
        if (actorId == Guid.Empty) throw new UnauthorizedException();
        var session = await store.AcquireAsync(contractId, ct);
        try
        {
            var assignment = await session.ReadAsync(ct);
            if (!assignment.PaymentOwnerUserId.HasValue || assignment.PaymentOwnerUserId == Guid.Empty)
                throw new ConflictException("CONTRACT_ACCOUNTANT_REQUIRED: Hợp đồng chưa có Kế toán phụ trách, chưa thể lập bảng thanh toán.");
            if (assignment.PaymentOwnerUserId != actorId)
                throw new ForbiddenException("Chỉ Kế toán phụ trách hợp đồng được lập bảng thanh toán.");
            await access.EnsureEligibleAccountantAsync(actorId, ct);
            return session;
        }
        catch { await session.DisposeAsync(); throw; }
    }
}
