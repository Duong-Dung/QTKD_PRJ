using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Contracts.Persistence;
using Qtkd.Modules.Identity.Persistence;
using Qtkd.Modules.Pricing.Persistence;
using Qtkd.Modules.Production.DTOs;
using Qtkd.Modules.Production.Entities;
using Qtkd.Modules.Production.Persistence;

namespace Qtkd.Modules.Production.Services;

public class ProductionService(ProductionDbContext db, ContractsDbContext contracts,
    PricingDbContext pricing, IdentityDbContext identity, IProductionPeriodGuard periods, TimeProvider clock)
{
    private async Task AuthorizeAsync(Guid actorId, CancellationToken ct)
    {
        var allowed = await identity.Users.AnyAsync(u => u.Id == actorId && u.IsActive
            && u.Department != null && u.Department.IsActive && u.Department.Code == "KT"
            && u.UserRoles.Any(ur => ur.Role!.RolePermissions.Any(rp => rp.Permission!.Code == "production.manage")), ct);
        if (!allowed) throw new ForbiddenException("Chỉ phòng Khai thác có quyền production.manage được thao tác sản lượng.");
    }

    private static void ValidateRange(Guid contractId, DateOnly from, DateOnly to)
    {
        if (contractId == Guid.Empty) throw new ValidationAppException("contractId", "Phải chọn hợp đồng.");
        if (from == default || to == default || from > to)
            throw new ValidationAppException("from", "Khoảng ngày không hợp lệ; from phải nhỏ hơn hoặc bằng to.");
    }

    private async Task<ProductionRecord> FindAsync(Guid id, CancellationToken ct) =>
        await db.Records.SingleOrDefaultAsync(x => x.Id == id, ct)
        ?? throw new NotFoundException("Sản lượng", id);

    private static ProductionRecordDto ToDto(ProductionRecord x) => new(x.Id, x.ContractId,
        x.ServiceCatalogItemId, x.ServiceCode, x.UnitOfMeasureId, x.Unit, x.OccurredOn, x.Quantity, x.Note);

    public async Task<ProductionRecordDto> GetAsync(Guid actorId, Guid id, CancellationToken ct = default)
    {
        await AuthorizeAsync(actorId, ct);
        return ToDto(await FindAsync(id, ct));
    }

    public async Task<IReadOnlyList<ProductionRecordDto>> ListAsync(Guid actorId, Guid contractId,
        DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        await AuthorizeAsync(actorId, ct);
        ValidateRange(contractId, from, to);
        var records = await db.Records.AsNoTracking().Where(x => x.ContractId == contractId
            && x.OccurredOn >= from && x.OccurredOn <= to).OrderBy(x => x.OccurredOn).ThenBy(x => x.Id).ToListAsync(ct);
        return records.Select(ToDto).ToArray();
    }

    public async Task<IReadOnlyList<ProductionTotalDto>> TotalsAsync(Guid actorId, Guid contractId,
        DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        await AuthorizeAsync(actorId, ct);
        ValidateRange(contractId, from, to);
        return await db.Records.AsNoTracking().Where(x => x.ContractId == contractId
            && x.OccurredOn >= from && x.OccurredOn <= to)
            .GroupBy(x => new { x.ServiceCatalogItemId, x.ServiceCode, x.UnitOfMeasureId, x.Unit })
            .OrderBy(g => g.Key.ServiceCode).ThenBy(g => g.Key.Unit)
            .Select(g => new ProductionTotalDto(g.Key.ServiceCatalogItemId, g.Key.ServiceCode,
                g.Key.UnitOfMeasureId, g.Key.Unit, g.Sum(x => x.Quantity)))
            .ToListAsync(ct);
    }

    public async Task<ProductionRecordDto> SaveAsync(Guid actorId, Guid? id,
        SaveProductionRecordRequest request, CancellationToken ct = default)
    {
        await AuthorizeAsync(actorId, ct);
        var record = id.HasValue ? await FindAsync(id.Value, ct) : new ProductionRecord();
        ValidateRange(request.ContractId, request.OccurredOn, request.OccurredOn);
        if (request.ServiceCatalogItemId == Guid.Empty || request.UnitOfMeasureId == Guid.Empty)
            throw new ValidationAppException("serviceCatalogItemId", "Phải chọn dịch vụ và đơn vị tính.");
        if (request.Quantity < 0 || request.Quantity > 99999999999999.9999m
            || decimal.Round(request.Quantity, 4) != request.Quantity)
            throw new ValidationAppException("quantity", "Số lượng phải không âm, tối đa 14 chữ số nguyên và 4 chữ số thập phân.");
        if (request.Note == null || request.Note.Length > 1000)
            throw new ValidationAppException("note", "Ghi chú tối đa 1000 ký tự.");

        var contract = await contracts.Contracts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.ContractId, ct)
            ?? throw new NotFoundException("Hợp đồng", request.ContractId);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(),
            TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh")).DateTime);
        if (contract.Status != ContractStatus.Active || today < contract.EffectiveFrom || today > contract.EffectiveTo)
            throw new ConflictException("Hợp đồng phải đang hiệu lực (Active và ngày hiện tại trong thời hạn hợp đồng).");
        if (request.OccurredOn < contract.EffectiveFrom || request.OccurredOn > contract.EffectiveTo)
            throw new ValidationAppException("occurredOn", "Ngày phát sinh phải trong hiệu lực hợp đồng.");

        var service = await pricing.ServiceCatalogItems.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == request.ServiceCatalogItemId, ct)
            ?? throw new NotFoundException("Dịch vụ", request.ServiceCatalogItemId);
        var unit = await pricing.UnitsOfMeasure.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == request.UnitOfMeasureId, ct)
            ?? throw new NotFoundException("Đơn vị tính", request.UnitOfMeasureId);
        // TASK-78 requires contract price-list membership; effective price selection belongs to other tasks.
        if (!await pricing.PriceItems.AnyAsync(x => x.PriceList!.ContractId == request.ContractId
            && x.ServiceCatalogItemId == service.Id && x.UnitOfMeasureId == unit.Id, ct))
            throw new ValidationAppException("serviceCatalogItemId", "Dịch vụ và đơn vị tính phải có trong bảng giá của hợp đồng.");

        var locations = new List<ProductionLocation> { new(request.ContractId, request.OccurredOn) };
        if (id.HasValue) locations.Add(new(record.ContractId, record.OccurredOn));
        await using var lease = await periods.AcquireWritableAsync(locations.Distinct().ToArray(), ct);
        record.ContractId = request.ContractId;
        record.CustomerId = contract.CustomerId;
        record.ServiceCatalogItemId = service.Id;
        record.ServiceCode = service.Code;
        record.UnitOfMeasureId = unit.Id;
        record.Unit = unit.Code;
        record.OccurredOn = request.OccurredOn;
        record.Quantity = request.Quantity;
        record.Note = request.Note;
        if (!id.HasValue) { record.CreatedBy = actorId; record.Source = "Manual"; db.Records.Add(record); }
        else record.UpdatedBy = actorId;
        await PersistAsync(ct);
        return ToDto(record);
    }

    public async Task DeleteAsync(Guid actorId, Guid id, CancellationToken ct = default)
    {
        await AuthorizeAsync(actorId, ct);
        var record = await FindAsync(id, ct);
        await using var lease = await periods.AcquireWritableAsync([new(record.ContractId, record.OccurredOn)], ct);
        db.Records.Remove(record);
        await PersistAsync(ct);
    }

    private async Task PersistAsync(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("Sản lượng đã được thay đổi bởi yêu cầu khác. Vui lòng tải lại.");
        }
    }
}
