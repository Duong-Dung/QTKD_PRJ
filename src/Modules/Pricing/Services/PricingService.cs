using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Common;
using Qtkd.BuildingBlocks.Contracts;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Pricing.DTOs;
using Qtkd.Modules.Pricing.Entities;
using Qtkd.Modules.Pricing.Persistence;

namespace Qtkd.Modules.Pricing.Services;

public interface IPricingService
{
    Task<PricingCatalogDto> GetCatalogAsync(CancellationToken ct = default);
    Task<PagedResult<PriceListDto>> GetPagedAsync(GetPriceListsQuery query, CancellationToken ct = default);
    Task<PriceListDto> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<PriceListDto> CreateAsync(CreatePriceListRequest request, string? actor = null, CancellationToken ct = default);
    Task<PriceListDto> UpdateAsync(Guid id, UpdatePriceListRequest request, string? actor = null, CancellationToken ct = default);
    Task DeleteAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<PriceListDto>> GetVersionsAsync(Guid id, CancellationToken ct = default);
    Task<PriceListDto> CreateNewVersionAsync(Guid id, CreatePriceListVersionRequest request, string? actor = null, CancellationToken ct = default);
    Task<PriceListOverlapResult> CheckOverlapAsync(
        Guid contractId,
        string serviceCategory,
        DateOnly validFrom,
        DateOnly validTo,
        Guid? excludeId = null,
        Guid? excludeVersionGroupId = null,
        CancellationToken ct = default);
    Task<PriceListDto> SubmitAsync(Guid id, string? actor = null, CancellationToken ct = default);
    Task<PriceListDto> ApproveAsync(Guid id, string? actor = null, CancellationToken ct = default);
    Task<PriceListDto> RejectAsync(Guid id, string reason, string? actor = null, CancellationToken ct = default);
}

public sealed class PricingService : IPricingService, IPricingUsageTracker
{
    private readonly PricingDbContext _dbContext;
    private readonly IContractLookupService _contractLookup;

    public PricingService(PricingDbContext dbContext, IContractLookupService contractLookup)
    {
        _dbContext = dbContext;
        _contractLookup = contractLookup;
    }

    public async Task<PricingCatalogDto> GetCatalogAsync(CancellationToken ct = default)
    {
        var services = await _dbContext.ServiceCatalog
            .AsNoTracking()
            .Where(s => s.IsActive)
            .OrderBy(s => s.Code)
            .Select(s => new ServiceCatalogItemDto(s.Id, s.Code, s.Name, s.ServiceCategory, s.DefaultUnit))
            .ToListAsync(ct);

        var units = await _dbContext.Units
            .AsNoTracking()
            .Where(u => u.IsActive)
            .OrderBy(u => u.Code)
            .Select(u => new UnitOfMeasureDto(u.Id, u.Code, u.Name))
            .ToListAsync(ct);

        return new PricingCatalogDto(services, units);
    }

    public async Task<PagedResult<PriceListDto>> GetPagedAsync(GetPriceListsQuery query, CancellationToken ct = default)
    {
        if (query.PageIndex < 1)
            throw new ValidationAppException(nameof(query.PageIndex), "PageIndex phải lớn hơn hoặc bằng 1.");
        if (query.PageSize < 1 || query.PageSize > 100)
            throw new ValidationAppException(nameof(query.PageSize), "PageSize phải từ 1 đến 100.");

        var q = _dbContext.PriceLists
            .AsNoTracking()
            .Include(p => p.Items)
            .AsQueryable();

        if (query.ContractId.HasValue)
        {
            q = q.Where(p => p.ContractId == query.ContractId.Value);
        }

        if (query.Status.HasValue)
        {
            q = q.Where(p => p.Status == query.Status.Value);
        }

        if (!string.IsNullOrWhiteSpace(query.Keyword))
        {
            var kw = query.Keyword.Trim().ToLowerInvariant();
            q = q.Where(p =>
                p.Code.ToLower().Contains(kw)
                || p.Name.ToLower().Contains(kw)
                || p.ServiceCategory.ToLower().Contains(kw));
        }

        var totalCount = await q.CountAsync(ct);
        var items = await q
            .OrderByDescending(p => p.CreatedAt)
            .ThenByDescending(p => p.Version)
            .Skip((query.PageIndex - 1) * query.PageSize)
            .Take(query.PageSize)
            .ToListAsync(ct);

        return new PagedResult<PriceListDto>(
            items.Select(MapToDto).ToList(),
            query.PageIndex,
            query.PageSize,
            totalCount);
    }

    public async Task<PriceListDto> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        var priceList = await _dbContext.PriceLists
            .AsNoTracking()
            .Include(p => p.Items)
            .FirstOrDefaultAsync(p => p.Id == id, ct);

        if (priceList is null)
        {
            throw new NotFoundException("Bảng giá", id);
        }

        return MapToDto(priceList);
    }

    public async Task<PriceListDto> CreateAsync(CreatePriceListRequest request, string? actor = null, CancellationToken ct = default)
    {
        if (request.ContractId == Guid.Empty)
        {
            throw new ValidationAppException(nameof(request.ContractId), "Hợp đồng không được để trống.");
        }

        // PRC-01: Mỗi bảng giá thuộc một hợp đồng đã được duyệt (Approved/Active)
        var contract = await _contractLookup.GetByIdAsync(request.ContractId, ct);
        if (contract is null)
        {
            throw new NotFoundException("Hợp đồng", request.ContractId);
        }

        if (!contract.IsApprovedOrActive)
        {
            throw new ConflictException(
                $"Hợp đồng '{contract.Code}' đang ở trạng thái '{contract.Status}'. Chỉ được tạo bảng giá cho hợp đồng đã được duyệt (Approved/Active) (PRC-01).");
        }

        ValidateMetadataAndDates(request.Name, request.ServiceCategory, request.ValidFrom, request.ValidTo);
        var validatedItems = await ValidateAndBuildItemsAsync(request.Items, ct);

        var code = string.IsNullOrWhiteSpace(request.Code)
            ? await GenerateUniqueCodeAsync(contract.Code, 1, ct)
            : request.Code.Trim();

        var codeExists = await _dbContext.PriceLists.AnyAsync(p => p.Code.ToLower() == code.ToLower(), ct);
        if (codeExists)
        {
            throw new ConflictException($"Mã bảng giá '{code}' đã tồn tại trong hệ thống.");
        }

        var id = Guid.CreateVersion7();
        var priceList = new PriceList
        {
            Id = id,
            Code = code,
            Name = request.Name.Trim(),
            ContractId = contract.Id,
            CustomerId = contract.CustomerId,
            ServiceCategory = request.ServiceCategory.Trim(),
            ValidFrom = request.ValidFrom,
            ValidTo = request.ValidTo,
            Version = 1,
            VersionGroupId = id,
            Status = PriceListStatus.Draft,
            IsUsed = false,
            CreatedAt = DateTimeOffset.UtcNow,
            CreatedBy = actor,
            Items = validatedItems
        };

        _dbContext.PriceLists.Add(priceList);
        await _dbContext.SaveChangesAsync(ct);

        return MapToDto(priceList);
    }

    public async Task<PriceListDto> UpdateAsync(Guid id, UpdatePriceListRequest request, string? actor = null, CancellationToken ct = default)
    {
        var priceList = await _dbContext.PriceLists
            .Include(p => p.Items)
            .FirstOrDefaultAsync(p => p.Id == id, ct);

        if (priceList is null)
        {
            throw new NotFoundException("Bảng giá", id);
        }

        // PRC-05: Bảng giá đã dùng thì chặn sửa và báo "hãy tạo phiên bản mới"
        if (priceList.IsUsed)
        {
            throw new ConflictException("Bảng giá đã được sử dụng để lập bảng thanh toán, hãy tạo phiên bản mới (PRC-05).");
        }

        // PRC-06: Chỉ sửa khi Draft hoặc Rejected
        if (priceList.Status is not (PriceListStatus.Draft or PriceListStatus.Rejected))
        {
            throw new ConflictException(
                $"Chỉ được phép chỉnh sửa bảng giá ở trạng thái Nháp (Draft) hoặc Từ chối (Rejected). Trạng thái hiện tại: {priceList.Status} (PRC-06).");
        }

        ValidateMetadataAndDates(request.Name, request.ServiceCategory, request.ValidFrom, request.ValidTo);
        var newItems = await ValidateAndBuildItemsAsync(request.Items, ct);

        priceList.Name = request.Name.Trim();
        priceList.ServiceCategory = request.ServiceCategory.Trim();
        priceList.ValidFrom = request.ValidFrom;
        priceList.ValidTo = request.ValidTo;
        priceList.UpdatedAt = DateTimeOffset.UtcNow;
        priceList.UpdatedBy = actor;

        _dbContext.PriceItems.RemoveRange(priceList.Items);
        priceList.Items.Clear();
        foreach (var item in newItems)
        {
            item.PriceListId = priceList.Id;
            priceList.Items.Add(item);
        }

        await _dbContext.SaveChangesAsync(ct);
        return MapToDto(priceList);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var priceList = await _dbContext.PriceLists
            .FirstOrDefaultAsync(p => p.Id == id, ct);

        if (priceList is null)
        {
            throw new NotFoundException("Bảng giá", id);
        }

        if (priceList.IsUsed)
        {
            throw new ConflictException("Bảng giá đã được sử dụng để lập bảng thanh toán, không thể xóa (PRC-05).");
        }

        if (priceList.Status is not (PriceListStatus.Draft or PriceListStatus.Rejected))
        {
            throw new ConflictException($"Chỉ được xóa bảng giá ở trạng thái Draft hoặc Rejected. Trạng thái hiện tại: {priceList.Status}.");
        }

        _dbContext.PriceLists.Remove(priceList);
        await _dbContext.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<PriceListDto>> GetVersionsAsync(Guid id, CancellationToken ct = default)
    {
        var target = await _dbContext.PriceLists
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == id, ct);

        if (target is null)
        {
            throw new NotFoundException("Bảng giá", id);
        }

        var groupId = target.VersionGroupId == Guid.Empty ? target.Id : target.VersionGroupId;
        var versions = await _dbContext.PriceLists
            .AsNoTracking()
            .Include(p => p.Items)
            .Where(p => p.VersionGroupId == groupId || p.Id == groupId)
            .OrderByDescending(p => p.Version)
            .ThenByDescending(p => p.CreatedAt)
            .ToListAsync(ct);

        return versions.Select(MapToDto).ToList();
    }

    public async Task<PriceListDto> CreateNewVersionAsync(
        Guid id,
        CreatePriceListVersionRequest request,
        string? actor = null,
        CancellationToken ct = default)
    {
        var source = await _dbContext.PriceLists
            .AsNoTracking()
            .Include(p => p.Items)
            .FirstOrDefaultAsync(p => p.Id == id, ct);

        if (source is null)
        {
            throw new NotFoundException("Bảng giá", id);
        }

        var contract = await _contractLookup.GetByIdAsync(source.ContractId, ct);
        if (contract is null || !contract.IsApprovedOrActive)
        {
            throw new ConflictException("Hợp đồng của bảng giá chưa được duyệt hoặc không còn hợp lệ để tạo phiên bản mới.");
        }

        var groupId = source.VersionGroupId == Guid.Empty ? source.Id : source.VersionGroupId;
        var maxVersion = await _dbContext.PriceLists
            .Where(p => p.VersionGroupId == groupId || p.Id == groupId)
            .MaxAsync(p => p.Version, ct);

        var nextVersion = maxVersion + 1;
        var validFrom = request.ValidFrom ?? source.ValidFrom;
        var validTo = request.ValidTo ?? source.ValidTo;
        var name = string.IsNullOrWhiteSpace(request.Name) ? source.Name : request.Name.Trim();

        ValidateMetadataAndDates(name, source.ServiceCategory, validFrom, validTo);

        List<PriceItem> clonedItems;
        if (request.Items is { Count: > 0 })
        {
            clonedItems = await ValidateAndBuildItemsAsync(request.Items, ct);
        }
        else
        {
            clonedItems = source.Items
                .Select(i => new PriceItem
                {
                    Id = Guid.CreateVersion7(),
                    ServiceCode = i.ServiceCode,
                    ServiceName = i.ServiceName,
                    Unit = i.Unit,
                    UnitPrice = i.UnitPrice
                })
                .ToList();
        }

        var baseCode = source.Code.Split("-v", StringSplitOptions.RemoveEmptyEntries)[0];
        var newCode = await GenerateUniqueCodeAsync(baseCode, nextVersion, ct);

        var newPriceList = new PriceList
        {
            Id = Guid.CreateVersion7(),
            Code = newCode,
            Name = name,
            ContractId = source.ContractId,
            CustomerId = source.CustomerId,
            ServiceCategory = source.ServiceCategory,
            ValidFrom = validFrom,
            ValidTo = validTo,
            Version = nextVersion,
            VersionGroupId = groupId,
            PreviousVersionId = source.Id,
            Status = PriceListStatus.Draft,
            IsUsed = false,
            CreatedAt = DateTimeOffset.UtcNow,
            CreatedBy = actor,
            Items = clonedItems
        };

        _dbContext.PriceLists.Add(newPriceList);
        await _dbContext.SaveChangesAsync(ct);

        return MapToDto(newPriceList);
    }

    public async Task<PriceListOverlapResult> CheckOverlapAsync(
        Guid contractId,
        string serviceCategory,
        DateOnly validFrom,
        DateOnly validTo,
        Guid? excludeId = null,
        Guid? excludeVersionGroupId = null,
        CancellationToken ct = default)
    {
        if (validFrom > validTo)
        {
            return new PriceListOverlapResult(false, "Ngày bắt đầu hiệu lực lớn hơn ngày kết thúc.", []);
        }

        var normalizedCategory = serviceCategory.Trim().ToLowerInvariant();
        var candidates = await _dbContext.PriceLists
            .AsNoTracking()
            .Include(p => p.Items)
            .Where(p =>
                p.ContractId == contractId
                && p.ServiceCategory.ToLower() == normalizedCategory
                && (p.Status == PriceListStatus.Effective || p.Status == PriceListStatus.Approved)
                && (!excludeId.HasValue || p.Id != excludeId.Value)
                && (!excludeVersionGroupId.HasValue || p.VersionGroupId != excludeVersionGroupId.Value)
                && p.ValidFrom <= validTo
                && validFrom <= p.ValidTo)
            .ToListAsync(ct);

        if (candidates.Count == 0)
        {
            return new PriceListOverlapResult(false, null, []);
        }

        var dtos = candidates.Select(MapToDto).ToList();
        return new PriceListOverlapResult(
            true,
            $"Khoảng hiệu lực {validFrom:dd/MM/yyyy} - {validTo:dd/MM/yyyy} bị chồng với bảng giá {string.Join(", ", dtos.Select(d => $"{d.Code} (v{d.Version})"))}.",
            dtos);
    }

    public async Task<PriceListDto> SubmitAsync(Guid id, string? actor = null, CancellationToken ct = default)
    {
        var priceList = await _dbContext.PriceLists
            .Include(p => p.Items)
            .FirstOrDefaultAsync(p => p.Id == id, ct);

        if (priceList is null)
        {
            throw new NotFoundException("Bảng giá", id);
        }

        if (priceList.Status is not (PriceListStatus.Draft or PriceListStatus.Rejected))
        {
            throw new ConflictException($"Chỉ được gửi duyệt bảng giá ở trạng thái Draft hoặc Rejected. Trạng thái hiện tại: {priceList.Status}.");
        }

        if (priceList.Items.Count == 0)
        {
            throw new ValidationAppException("Items", "Bảng giá cần có ít nhất 1 dòng dịch vụ trước khi gửi duyệt.");
        }

        priceList.Status = PriceListStatus.Submitted;
        priceList.RejectReason = null;
        priceList.UpdatedAt = DateTimeOffset.UtcNow;
        priceList.UpdatedBy = actor;

        await _dbContext.SaveChangesAsync(ct);
        return MapToDto(priceList);
    }

    public async Task<PriceListDto> ApproveAsync(Guid id, string? actor = null, CancellationToken ct = default)
    {
        var priceList = await _dbContext.PriceLists
            .Include(p => p.Items)
            .FirstOrDefaultAsync(p => p.Id == id, ct);

        if (priceList is null)
        {
            throw new NotFoundException("Bảng giá", id);
        }

        if (priceList.Status is not (PriceListStatus.Draft or PriceListStatus.Submitted))
        {
            throw new ConflictException($"Không thể duyệt bảng giá ở trạng thái '{priceList.Status}'.");
        }

        var overlap = await CheckOverlapAsync(
            priceList.ContractId,
            priceList.ServiceCategory,
            priceList.ValidFrom,
            priceList.ValidTo,
            excludeId: priceList.Id,
            excludeVersionGroupId: priceList.VersionGroupId,
            ct: ct);

        if (overlap.HasOverlap)
        {
            throw new ConflictException(overlap.Message ?? "Hiệu lực bảng giá bị chồng với bảng giá khác (PRC-03).");
        }

        priceList.Status = PriceListStatus.Approved;
        priceList.UpdatedAt = DateTimeOffset.UtcNow;
        priceList.UpdatedBy = actor;

        await _dbContext.SaveChangesAsync(ct);
        return MapToDto(priceList);
    }

    public async Task<PriceListDto> RejectAsync(Guid id, string reason, string? actor = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ValidationAppException(nameof(reason), "Vui lòng nhập lý do từ chối bảng giá.");
        }

        var priceList = await _dbContext.PriceLists
            .Include(p => p.Items)
            .FirstOrDefaultAsync(p => p.Id == id, ct);

        if (priceList is null)
        {
            throw new NotFoundException("Bảng giá", id);
        }

        if (priceList.Status != PriceListStatus.Submitted)
        {
            throw new ConflictException($"Chỉ được từ chối bảng giá đang chờ duyệt (Submitted). Trạng thái hiện tại: {priceList.Status}.");
        }

        priceList.Status = PriceListStatus.Rejected;
        priceList.RejectReason = reason.Trim();
        priceList.UpdatedAt = DateTimeOffset.UtcNow;
        priceList.UpdatedBy = actor;

        await _dbContext.SaveChangesAsync(ct);
        return MapToDto(priceList);
    }

    public async Task MarkContractPriceListsUsedAsync(Guid contractId, DateOnly fromDate, DateOnly toDate, CancellationToken ct = default)
    {
        var overlapping = await _dbContext.PriceLists
            .Where(p =>
                p.ContractId == contractId
                && p.Status == PriceListStatus.Effective
                && !p.IsUsed
                && p.ValidFrom <= toDate
                && fromDate <= p.ValidTo)
            .ToListAsync(ct);

        if (overlapping.Count == 0)
        {
            return;
        }

        foreach (var pl in overlapping)
        {
            pl.IsUsed = true;
            pl.UpdatedAt = DateTimeOffset.UtcNow;
        }

        await _dbContext.SaveChangesAsync(ct);
    }

    private static void ValidateMetadataAndDates(string name, string serviceCategory, DateOnly validFrom, DateOnly validTo)
    {
        var errors = new Dictionary<string, string[]>();

        if (string.IsNullOrWhiteSpace(name))
        {
            errors["Name"] = ["Tên bảng giá không được để trống."];
        }

        if (string.IsNullOrWhiteSpace(serviceCategory))
        {
            errors["ServiceCategory"] = ["Nhóm dịch vụ không được để trống."];
        }

        // PRC-02: Ngày bắt đầu không lớn hơn ngày kết thúc
        if (validFrom > validTo)
        {
            errors["ValidTo"] = ["Ngày bắt đầu hiệu lực không được lớn hơn ngày kết thúc (PRC-02)."];
        }

        if (errors.Count > 0)
        {
            throw new ValidationAppException(errors, "Thông tin bảng giá không hợp lệ.");
        }
    }

    private async Task<List<PriceItem>> ValidateAndBuildItemsAsync(IReadOnlyList<PriceItemRequest> itemRequests, CancellationToken ct)
    {
        if (itemRequests is null || itemRequests.Count == 0)
        {
            throw new ValidationAppException("Items", "Bảng giá phải có ít nhất một dòng giá dịch vụ.");
        }

        var catalogServices = await _dbContext.ServiceCatalog
            .AsNoTracking()
            .Where(s => s.IsActive)
            .ToDictionaryAsync(s => s.Code.ToUpperInvariant(), s => s, ct);

        var activeUnits = await _dbContext.Units
            .AsNoTracking()
            .Where(u => u.IsActive)
            .ToDictionaryAsync(u => u.Code.ToLowerInvariant(), u => u, ct);

        var seenServiceCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<PriceItem>(itemRequests.Count);

        for (var idx = 0; idx < itemRequests.Count; idx++)
        {
            var req = itemRequests[idx];
            var normalizedCode = req.ServiceCode?.Trim().ToUpperInvariant() ?? string.Empty;

            if (string.IsNullOrWhiteSpace(normalizedCode))
            {
                throw new ValidationAppException($"Items[{idx}].ServiceCode", $"Dòng {idx + 1}: Mã dịch vụ không được để trống.");
            }

            if (!seenServiceCodes.Add(normalizedCode))
            {
                throw new ValidationAppException($"Items[{idx}].ServiceCode", $"Dịch vụ '{normalizedCode}' bị trùng trong cùng bảng giá.");
            }

            if (!catalogServices.TryGetValue(normalizedCode, out var catalogService))
            {
                throw new ValidationAppException($"Items[{idx}].ServiceCode", $"Dịch vụ '{req.ServiceCode}' không tồn tại trong danh mục dịch vụ đang hoạt động.");
            }

            var unitCode = string.IsNullOrWhiteSpace(req.Unit)
                ? catalogService.DefaultUnit
                : req.Unit.Trim();

            if (!activeUnits.TryGetValue(unitCode.ToLowerInvariant(), out var unitEntity))
            {
                throw new ValidationAppException($"Items[{idx}].Unit", $"Đơn vị tính '{unitCode}' không tồn tại trong danh mục đơn vị tính.");
            }

            if (req.UnitPrice < 0)
            {
                throw new ValidationAppException($"Items[{idx}].UnitPrice", $"Dịch vụ '{catalogService.Name}': đơn giá không được âm.");
            }

            result.Add(new PriceItem
            {
                Id = Guid.CreateVersion7(),
                ServiceCode = catalogService.Code,
                ServiceName = catalogService.Name,
                Unit = unitEntity.Code,
                UnitPrice = req.UnitPrice
            });
        }

        return result;
    }

    private async Task<string> GenerateUniqueCodeAsync(string prefix, int version, CancellationToken ct)
    {
        var cleanPrefix = string.IsNullOrWhiteSpace(prefix) ? "BG" : prefix.Trim();
        var candidate = cleanPrefix.StartsWith("BG-", StringComparison.OrdinalIgnoreCase)
            ? $"{cleanPrefix}-v{version}"
            : $"BG-{cleanPrefix}-v{version}";

        if (!await _dbContext.PriceLists.AnyAsync(p => p.Code.ToLower() == candidate.ToLower(), ct))
        {
            return candidate;
        }

        var suffix = 2;
        while (true)
        {
            var next = $"{candidate}-{suffix}";
            if (!await _dbContext.PriceLists.AnyAsync(p => p.Code.ToLower() == next.ToLower(), ct))
            {
                return next;
            }
            suffix++;
        }
    }

    internal static PriceListDto MapToDto(PriceList p)
    {
        return new PriceListDto(
            p.Id,
            p.Code,
            p.Name,
            p.CustomerId,
            p.ContractId,
            p.ServiceCategory,
            p.ValidFrom,
            p.ValidTo,
            p.Version,
            p.VersionGroupId,
            p.PreviousVersionId,
            p.Status,
            p.Status.ToString(),
            p.IsUsed,
            p.RejectReason,
            p.CreatedAt,
            p.UpdatedAt,
            p.Items
                .OrderBy(i => i.ServiceCode)
                .Select(i => new PriceItemDto(i.Id, i.ServiceCode, i.ServiceName, i.Unit, i.UnitPrice))
                .ToList());
    }
}
