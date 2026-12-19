using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Contracts.Persistence;
using Qtkd.Modules.Production.DTOs;
using Qtkd.Modules.Production.Persistence;

namespace Qtkd.Modules.Production.Periods;

public class ProductionPeriodService(IProductionPeriodStore store, IProductionPeriodPaymentGuard payments,
    ProductionPeriodAccess access, ContractsDbContext contracts, ProductionDbContext production, TimeProvider clock)
{
    private static void ValidateContractId(Guid contractId)
    {
        if (contractId == Guid.Empty) throw new ValidationAppException("contractId", "Phải chọn hợp đồng.");
    }

    private static ProductionPeriodDto ToDto(ProductionPeriodSnapshot p) => new(p.Id, p.ContractId,
        p.From, p.To, p.Status.ToString(), p.CreatedBy, p.CreatedAt, p.ClosedBy, p.ClosedAt, p.UpdatedBy, p.UpdatedAt);

    public async Task<IReadOnlyList<ProductionPeriodDto>> ListAsync(Guid actorId, Guid contractId, CancellationToken ct = default)
    {
        await access.EnsureAsync(actorId, false, ct);
        ValidateContractId(contractId);
        if (!await contracts.Contracts.AnyAsync(x => x.Id == contractId, ct)) throw new NotFoundException("Hợp đồng", contractId);
        await using var session = await store.AcquireAsync([contractId], ct);
        return (await session.ListAsync(contractId, ct)).OrderBy(x => x.From).ThenBy(x => x.Id).Select(ToDto).ToArray();
    }

    public async Task<ProductionPeriodDto> CreateAsync(Guid actorId, Guid contractId,
        CreateProductionPeriodRequest request, CancellationToken ct = default)
    {
        await access.EnsureAsync(actorId, false, ct);
        ValidateContractId(contractId);
        if (request.From == default || request.To == default || request.From > request.To)
            throw new ValidationAppException("from", "Khoảng ngày bắt buộc và từ ngày không được lớn hơn đến ngày.");
        var contract = await contracts.Contracts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == contractId, ct)
            ?? throw new NotFoundException("Hợp đồng", contractId);
        if (request.From < contract.EffectiveFrom || request.To > contract.EffectiveTo)
            throw new ValidationAppException("from", "Kỳ phải nằm trong thời gian hiệu lực hợp đồng.");
        await using var session = await store.AcquireAsync([contractId], ct);
        var existing = await session.ListAsync(contractId, ct);
        if (existing.Any(x => x.From <= request.To && request.From <= x.To))
            throw new ConflictException("PRODUCTION_PERIOD_OVERLAP: Kỳ chồng ngày với kỳ khác của hợp đồng.");
        var period = new ProductionPeriodSnapshot(Guid.CreateVersion7(), contractId, request.From, request.To,
            ProductionPeriodStatus.Open, actorId, clock.GetUtcNow());
        await session.SaveAsync(period, new("Created", actorId, period.CreatedAt, null, null, period), ct);
        return ToDto(period);
    }

    public async Task<ProductionPeriodDto> CloseAsync(Guid actorId, Guid contractId, Guid periodId, CancellationToken ct = default)
    {
        await access.EnsureAsync(actorId, false, ct);
        ValidateContractId(contractId);
        await using var session = await store.AcquireAsync([contractId], ct);
        var before = (await session.ListAsync(contractId, ct)).SingleOrDefault(x => x.Id == periodId)
            ?? throw new NotFoundException("Kỳ", periodId);
        if (before.Status != ProductionPeriodStatus.Open) throw new ConflictException("Kỳ đã chốt.");
        if (!await production.Records.AnyAsync(x => x.ContractId == contractId
            && x.OccurredOn >= before.From && x.OccurredOn <= before.To, ct))
            throw new ConflictException("PRODUCTION_PERIOD_EMPTY: Không thể chốt kỳ chưa có bản ghi sản lượng.");
        var now = clock.GetUtcNow();
        var after = before with { Status = ProductionPeriodStatus.Closed, ClosedBy = actorId,
            ClosedAt = now, UpdatedBy = actorId, UpdatedAt = now };
        await session.SaveAsync(after, new("Closed", actorId, now, null, before, after), ct);
        return ToDto(after);
    }

    public async Task<ProductionPeriodDto> UnlockAsync(Guid actorId, Guid contractId, Guid periodId,
        UnlockProductionPeriodRequest request, CancellationToken ct = default)
    {
        await access.EnsureAsync(actorId, true, ct);
        ValidateContractId(contractId);
        if (string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Length > 1000)
            throw new ValidationAppException("reason", "Bắt buộc lý do mở khóa, tối đa 1000 ký tự.");
        await using var session = await store.AcquireAsync([contractId], ct);
        var before = (await session.ListAsync(contractId, ct)).SingleOrDefault(x => x.Id == periodId)
            ?? throw new NotFoundException("Kỳ", periodId);
        if (before.Status != ProductionPeriodStatus.Closed) throw new ConflictException("Chỉ mở khóa kỳ đã chốt.");
        await payments.EnsureCanUnlockAsync(contractId, periodId, ct);
        var now = clock.GetUtcNow();
        var after = before with { Status = ProductionPeriodStatus.Open, ClosedBy = null,
            ClosedAt = null, UpdatedBy = actorId, UpdatedAt = now };
        await session.SaveAsync(after, new("Unlocked", actorId, now, request.Reason.Trim(), before, after), ct);
        return ToDto(after);
    }
}
