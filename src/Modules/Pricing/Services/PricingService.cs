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
        IReadOnlyCollection<Guid>? excludeChainIds = null,
        CancellationToken ct = default);
    Task<PriceListDto> SubmitAsync(Guid id, string? actor = null, CancellationToken ct = default);
    Task<PriceListDto> ApproveAsync(Guid id, string? actor = null, CancellationToken ct = default);
    Task<PriceListDto> RejectAsync(Guid id, string reason, string? actor = null, CancellationToken ct = default);
}

public sealed class PricingService : IPricingService, IPricingUsageTracker, IPricingAddendumApplier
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
        var categories = await _dbContext.ServiceCategories
            .AsNoTracking()
            .Where(c => c.IsActive)
            .OrderBy(c => c.DisplayOrder)
            .ThenBy(c => c.Code)
            .Select(c => new ServiceCategoryDto(c.Id, c.Code, c.Name, c.Description))
            .ToListAsync(ct);

        var services = await _dbContext.ServiceCatalogItems
            .AsNoTracking()
            .Include(s => s.ServiceCategory)
            .Where(s => s.IsActive)
            .OrderBy(s => s.Code)
            .Select(s => new ServiceCatalogItemDto(
                s.Id,
                s.Code,
                s.Name,
                s.ServiceCategoryId,
                s.ServiceCategory != null ? s.ServiceCategory.Code : string.Empty,
                s.ServiceCategory != null ? s.ServiceCategory.Name : string.Empty,
                s.UnitOfMeasureId,
                s.DefaultUnit,
                s.DefaultUnitPrice,
                s.VatRate))
            .ToListAsync(ct);

        var units = await _dbContext.UnitsOfMeasure
            .AsNoTracking()
            .Where(u => u.IsActive)
            .OrderBy(u => u.Code)
            .Select(u => new UnitOfMeasureDto(u.Id, u.Code, u.Name, u.Symbol))
            .ToListAsync(ct);

        return new PricingCatalogDto(categories, services, units);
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
        var category = await ResolveServiceCategoryAsync(request.ServiceCategory, ct);
        var validatedItems = await ValidateAndBuildItemsAsync(request.Items, ct);

        var code = string.IsNullOrWhiteSpace(request.Code)
            ? await GenerateUniqueCodeAsync(contract.Code, ct)
            : request.Code.Trim();

        var codeExists = await _dbContext.PriceLists.AnyAsync(p => p.Code.ToLower() == code.ToLower() && p.Version == 1, ct);
        if (codeExists)
        {
            throw new ConflictException($"Mã bảng giá '{code}' (v1) đã tồn tại trong hệ thống.");
        }

        var priceList = new PriceList
        {
            Id = Guid.CreateVersion7(),
            Code = code,
            Name = request.Name.Trim(),
            Scope = PriceListScope.Contract,
            ContractId = contract.Id,
            CustomerId = contract.CustomerId,
            ServiceCategoryId = category?.Id,
            ServiceCategory = category?.Code ?? request.ServiceCategory.Trim(),
            ValidFrom = request.ValidFrom,
            ValidTo = request.ValidTo,
            Currency = "VND",
            Version = 1,
            Status = PriceListStatus.Draft,
            IsUsed = false,
            Description = request.Description?.Trim(),
            CreatedAt = DateTimeOffset.UtcNow,
            CreatedBy = ParseActorId(actor),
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

        // PRC-06: Chỉ được chỉnh sửa bảng giá ở trạng thái Draft hoặc Rejected.
        if (priceList.Status is not (PriceListStatus.Draft or PriceListStatus.Rejected))
        {
            throw new ConflictException(
                $"Chỉ được chỉnh sửa bảng giá ở trạng thái Nháp (Draft) hoặc Từ chối (Rejected). Trạng thái hiện tại: {priceList.Status} (PRC-06).");
        }

        ValidateMetadataAndDates(request.Name, request.ServiceCategory, request.ValidFrom, request.ValidTo);
        var category = await ResolveServiceCategoryAsync(request.ServiceCategory, ct);
        var newItems = await ValidateAndBuildItemsAsync(request.Items, ct);

        priceList.Name = request.Name.Trim();
        priceList.ServiceCategoryId = category?.Id;
        priceList.ServiceCategory = category?.Code ?? request.ServiceCategory.Trim();
        priceList.ValidFrom = request.ValidFrom;
        priceList.ValidTo = request.ValidTo;
        priceList.Description = request.Description?.Trim();
        priceList.UpdatedAt = DateTimeOffset.UtcNow;
        priceList.UpdatedBy = ParseActorId(actor);

        _dbContext.PriceItems.RemoveRange(priceList.Items);
        priceList.Items.Clear();
        foreach (var item in newItems)
        {
            item.PriceListId = priceList.Id;
        }

        _dbContext.PriceItems.AddRange(newItems);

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
        var chain = await LoadVersionChainAsync(id, ct);
        return chain
            .OrderByDescending(p => p.Version)
            .ThenByDescending(p => p.CreatedAt)
            .Select(MapToDto)
            .ToList();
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

        var chain = await LoadVersionChainAsync(id, ct);
        var nextVersion = chain.Max(p => p.Version) + 1;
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
                    ServiceCatalogItemId = i.ServiceCatalogItemId,
                    UnitOfMeasureId = i.UnitOfMeasureId,
                    ServiceCode = i.ServiceCode,
                    ServiceName = i.ServiceName,
                    Unit = i.Unit,
                    UnitPrice = i.UnitPrice,
                    VatRate = i.VatRate,
                    MinQuantity = i.MinQuantity,
                    Note = i.Note
                })
                .ToList();
        }

        var newPriceList = new PriceList
        {
            Id = Guid.CreateVersion7(),
            Code = source.Code,
            Name = name,
            Scope = source.Scope,
            ContractId = source.ContractId,
            CustomerId = source.CustomerId,
            ServiceCategoryId = source.ServiceCategoryId,
            ServiceCategory = source.ServiceCategory,
            ValidFrom = validFrom,
            ValidTo = validTo,
            Currency = source.Currency,
            Version = nextVersion,
            PreviousVersionId = source.Id,
            Status = PriceListStatus.Draft,
            IsUsed = false,
            Description = request.Description?.Trim() ?? source.Description,
            CreatedAt = DateTimeOffset.UtcNow,
            CreatedBy = ParseActorId(actor),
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
        IReadOnlyCollection<Guid>? excludeChainIds = null,
        CancellationToken ct = default)
    {
        if (validFrom > validTo)
        {
            return new PriceListOverlapResult(false, "Ngày bắt đầu hiệu lực lớn hơn ngày kết thúc.", []);
        }

        var resolvedCategory = await ResolveServiceCategoryAsync(serviceCategory, ct);
        var normalizedCategory = (resolvedCategory?.Code ?? serviceCategory).Trim().ToLowerInvariant();
        var normalizedRaw = serviceCategory.Trim().ToLowerInvariant();

        var candidates = await _dbContext.PriceLists
            .AsNoTracking()
            .Include(p => p.Items)
            .Where(p =>
                p.ContractId == contractId
                && (p.ServiceCategory.ToLower() == normalizedCategory
                    || p.ServiceCategory.ToLower() == normalizedRaw
                    || (resolvedCategory != null && p.ServiceCategoryId == resolvedCategory.Id))
                && (p.Status == PriceListStatus.Effective || p.Status == PriceListStatus.Approved)
                && (!excludeId.HasValue || p.Id != excludeId.Value)
                && p.ValidFrom <= validTo
                && validFrom <= p.ValidTo)
            .ToListAsync(ct);

        if (excludeChainIds is { Count: > 0 })
        {
            candidates = candidates.Where(c => !excludeChainIds.Contains(c.Id)).ToList();
        }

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
        priceList.RejectionReason = null;
        priceList.UpdatedAt = DateTimeOffset.UtcNow;
        priceList.UpdatedBy = ParseActorId(actor);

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

        var chain = await LoadVersionChainAsync(priceList.Id, ct);
        var chainIds = chain.Select(c => c.Id).ToHashSet();

        var overlap = await CheckOverlapAsync(
            priceList.ContractId,
            priceList.ServiceCategory,
            priceList.ValidFrom,
            priceList.ValidTo,
            excludeId: priceList.Id,
            excludeChainIds: chainIds,
            ct: ct);

        if (overlap.HasOverlap)
        {
            throw new ConflictException(overlap.Message ?? "Hiệu lực bảng giá bị chồng với bảng giá khác (PRC-03).");
        }

        priceList.Status = PriceListStatus.Approved;
        priceList.UpdatedAt = DateTimeOffset.UtcNow;
        priceList.UpdatedBy = ParseActorId(actor);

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
        priceList.RejectionReason = reason.Trim();
        priceList.UpdatedAt = DateTimeOffset.UtcNow;
        priceList.UpdatedBy = ParseActorId(actor);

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

    public async Task MarkPriceListsUsedAsync(IReadOnlyCollection<Guid> priceListIds, CancellationToken ct = default)
    {
        if (priceListIds is null || priceListIds.Count == 0)
        {
            return;
        }

        var targets = await _dbContext.PriceLists
            .Where(p => priceListIds.Contains(p.Id) && !p.IsUsed)
            .ToListAsync(ct);

        if (targets.Count == 0)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        foreach (var pl in targets)
        {
            pl.IsUsed = true;
            pl.UpdatedAt = now;
        }

        await _dbContext.SaveChangesAsync(ct);
    }

    private async Task<List<PriceList>> LoadVersionChainAsync(Guid id, CancellationToken ct)
    {
        var target = await _dbContext.PriceLists
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == id, ct)
            ?? throw new NotFoundException("Bảng giá", id);

        var contractLists = await _dbContext.PriceLists
            .AsNoTracking()
            .Include(p => p.Items)
            .Where(p => p.ContractId == target.ContractId)
            .ToListAsync(ct);

        var byId = contractLists.ToDictionary(p => p.Id);
        var root = target;
        var guard = 0;
        while (root.PreviousVersionId.HasValue && byId.TryGetValue(root.PreviousVersionId.Value, out var parent) && guard++ < 100)
        {
            root = parent;
        }

        var childrenByParent = contractLists
            .Where(p => p.PreviousVersionId.HasValue)
            .GroupBy(p => p.PreviousVersionId!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());

        var result = new List<PriceList>();
        var queue = new Queue<PriceList>();
        var visited = new HashSet<Guid>();
        queue.Enqueue(root);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!visited.Add(current.Id)) continue;
            result.Add(current);

            if (childrenByParent.TryGetValue(current.Id, out var kids))
            {
                foreach (var kid in kids)
                {
                    queue.Enqueue(kid);
                }
            }
        }

        return result;
    }

    private async Task<ServiceCategory?> ResolveServiceCategoryAsync(string input, CancellationToken ct)
    {
        var normalized = input.Trim().ToLowerInvariant();
        return await _dbContext.ServiceCategories
            .AsNoTracking()
            .FirstOrDefaultAsync(
                c => c.Code.ToLower() == normalized || c.Name.ToLower() == normalized,
                ct);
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

        var catalogServices = await _dbContext.ServiceCatalogItems
            .AsNoTracking()
            .Where(s => s.IsActive)
            .ToDictionaryAsync(s => s.Code.ToUpperInvariant(), s => s, ct);

        var activeUnits = await _dbContext.UnitsOfMeasure
            .AsNoTracking()
            .Where(u => u.IsActive)
            .ToListAsync(ct);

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

            var unitInput = string.IsNullOrWhiteSpace(req.Unit)
                ? catalogService.DefaultUnit
                : req.Unit.Trim();

            var unitEntity = activeUnits.FirstOrDefault(u =>
                string.Equals(u.Code, unitInput, StringComparison.OrdinalIgnoreCase)
                || string.Equals(u.Name, unitInput, StringComparison.OrdinalIgnoreCase));

            if (unitEntity is null)
            {
                throw new ValidationAppException($"Items[{idx}].Unit", $"Đơn vị tính '{unitInput}' không tồn tại trong danh mục đơn vị tính.");
            }

            if (req.UnitPrice < 0)
            {
                throw new ValidationAppException($"Items[{idx}].UnitPrice", $"Dịch vụ '{catalogService.Name}': đơn giá không được âm.");
            }

            var vatRate = req.VatRate ?? catalogService.VatRate;
            if (vatRate is < 0 or > 1)
            {
                throw new ValidationAppException($"Items[{idx}].VatRate", "Thuế suất VAT phải nằm trong khoảng 0 đến 1.");
            }

            result.Add(new PriceItem
            {
                Id = Guid.CreateVersion7(),
                ServiceCatalogItemId = catalogService.Id,
                UnitOfMeasureId = unitEntity.Id,
                ServiceCode = catalogService.Code,
                ServiceName = catalogService.Name,
                Unit = unitEntity.Name,
                UnitPrice = req.UnitPrice,
                VatRate = vatRate,
                MinQuantity = req.MinQuantity,
                Note = req.Note?.Trim()
            });
        }

        return result;
    }

    /// <summary>
    /// TASK-107: Áp dụng điều chỉnh đơn giá từ Phụ lục hợp đồng đã duyệt khi đến ngày hiệu lực.
    /// Tách mốc thời gian trên bảng giá đang hiệu lực (ValidTo = effectiveFrom - 1) và tạo phiên bản Effective mới từ effectiveFrom..contractEffectiveTo
    /// để không làm sai lệch snapshot/giá kỳ trước và không chồng lấn hiệu lực bảng giá.
    /// </summary>
    public async Task ApplyAddendumPriceChangesAsync(
        Guid contractId,
        string addendumCode,
        DateOnly effectiveFrom,
        DateOnly contractEffectiveTo,
        IReadOnlyList<AddendumPriceItemChange> priceChanges,
        CancellationToken ct = default)
    {
        if (priceChanges is null || priceChanges.Count == 0)
        {
            return;
        }

        var changeMap = priceChanges
            .GroupBy(c => c.ServiceCode.Trim().ToUpperInvariant(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);

        var activeLists = await _dbContext.PriceLists
            .Include(p => p.Items)
            .Where(p => p.ContractId == contractId
                        && (p.Status == PriceListStatus.Effective || p.Status == PriceListStatus.Approved)
                        && p.ValidFrom <= effectiveFrom
                        && p.ValidTo >= effectiveFrom)
            .OrderByDescending(p => p.Version)
            .ToListAsync(ct);

        if (activeLists.Count == 0)
        {
            return;
        }

        var catalogByCode = await _dbContext.ServiceCatalogItems
            .AsNoTracking()
            .Where(s => s.IsActive)
            .ToDictionaryAsync(s => s.Code.ToUpperInvariant(), s => s, ct);

        var activeUnits = await _dbContext.UnitsOfMeasure
            .AsNoTracking()
            .Where(u => u.IsActive)
            .ToListAsync(ct);

        var matchedAny = false;
        var now = DateTimeOffset.UtcNow;

        foreach (var source in activeLists)
        {
            var hasMatchingService = source.Items.Any(i => changeMap.ContainsKey(i.ServiceCode));
            if (!hasMatchingService && matchedAny)
            {
                continue;
            }

            if (!hasMatchingService)
            {
                // Fallback: nếu bảng giá có ServiceCategory trùng với service trong catalog thì vẫn áp dụng vào bảng giá đầu tiên
                var matchesCategory = changeMap.Keys.Any(code =>
                    catalogByCode.TryGetValue(code, out var catItem)
                    && source.ServiceCategoryId.HasValue
                    && catItem.ServiceCategoryId == source.ServiceCategoryId.Value);
                if (!matchesCategory)
                {
                    continue;
                }
            }

            matchedAny = true;
            var originalValidTo = source.ValidTo > contractEffectiveTo ? source.ValidTo : contractEffectiveTo;
            if (originalValidTo < effectiveFrom)
            {
                originalValidTo = effectiveFrom;
            }

            if (effectiveFrom > source.ValidFrom)
            {
                source.ValidTo = effectiveFrom.AddDays(-1);
                source.UpdatedAt = now;
            }
            else
            {
                source.Status = PriceListStatus.Expired;
                source.UpdatedAt = now;
            }

            var currentMaxVersion = await _dbContext.PriceLists
                .Where(p => p.Code == source.Code)
                .MaxAsync(p => p.Version, ct);

            var nextItems = new List<PriceItem>();
            var handledCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var existingItem in source.Items)
            {
                handledCodes.Add(existingItem.ServiceCode);
                var unitPrice = existingItem.UnitPrice;
                var unit = existingItem.Unit;
                var unitOfMeasureId = existingItem.UnitOfMeasureId;
                var note = existingItem.Note;

                if (changeMap.TryGetValue(existingItem.ServiceCode, out var change))
                {
                    unitPrice = change.NewUnitPrice;
                    note = string.IsNullOrWhiteSpace(note)
                        ? $"Điều chỉnh theo {addendumCode}"
                        : $"{note} | {addendumCode}";
                    if (!string.IsNullOrWhiteSpace(change.Unit))
                    {
                        var matchedUnit = activeUnits.FirstOrDefault(u =>
                            string.Equals(u.Code, change.Unit.Trim(), StringComparison.OrdinalIgnoreCase)
                            || string.Equals(u.Name, change.Unit.Trim(), StringComparison.OrdinalIgnoreCase));
                        if (matchedUnit is not null)
                        {
                            unit = matchedUnit.Name;
                            unitOfMeasureId = matchedUnit.Id;
                        }
                    }
                }

                nextItems.Add(new PriceItem
                {
                    Id = Guid.CreateVersion7(),
                    ServiceCatalogItemId = existingItem.ServiceCatalogItemId,
                    UnitOfMeasureId = unitOfMeasureId,
                    ServiceCode = existingItem.ServiceCode,
                    ServiceName = existingItem.ServiceName,
                    Unit = unit,
                    UnitPrice = unitPrice,
                    VatRate = existingItem.VatRate,
                    MinQuantity = existingItem.MinQuantity,
                    Note = note
                });
            }

            foreach (var kvp in changeMap)
            {
                if (handledCodes.Contains(kvp.Key) || !catalogByCode.TryGetValue(kvp.Key, out var catItem))
                {
                    continue;
                }

                if (source.ServiceCategoryId.HasValue && catItem.ServiceCategoryId != source.ServiceCategoryId.Value)
                {
                    continue;
                }

                var unitName = string.IsNullOrWhiteSpace(kvp.Value.Unit) ? catItem.DefaultUnit : kvp.Value.Unit.Trim();
                var unitEntity = activeUnits.FirstOrDefault(u =>
                    string.Equals(u.Code, unitName, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(u.Name, unitName, StringComparison.OrdinalIgnoreCase))
                    ?? activeUnits.FirstOrDefault(u =>
                        string.Equals(u.Code, catItem.DefaultUnit, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(u.Name, catItem.DefaultUnit, StringComparison.OrdinalIgnoreCase));

                nextItems.Add(new PriceItem
                {
                    Id = Guid.CreateVersion7(),
                    ServiceCatalogItemId = catItem.Id,
                    UnitOfMeasureId = unitEntity?.Id,
                    ServiceCode = catItem.Code,
                    ServiceName = catItem.Name,
                    Unit = unitEntity?.Name ?? unitName,
                    UnitPrice = kvp.Value.NewUnitPrice,
                    VatRate = catItem.VatRate,
                    Note = $"Bổ sung theo {addendumCode}"
                });
            }

            var updatedPriceList = new PriceList
            {
                Id = Guid.CreateVersion7(),
                Code = source.Code,
                Name = source.Name.Contains($"({addendumCode})", StringComparison.OrdinalIgnoreCase)
                    ? source.Name
                    : $"{source.Name} ({addendumCode})",
                Scope = source.Scope,
                ContractId = source.ContractId,
                CustomerId = source.CustomerId,
                ServiceCategoryId = source.ServiceCategoryId,
                ServiceCategory = source.ServiceCategory,
                ValidFrom = effectiveFrom,
                ValidTo = originalValidTo,
                Currency = source.Currency,
                Version = currentMaxVersion + 1,
                PreviousVersionId = source.Id,
                Status = PriceListStatus.Effective,
                IsUsed = false,
                Description = $"Áp dụng đơn giá từ phụ lục {addendumCode} (hiệu lực {effectiveFrom:dd/MM/yyyy}).",
                CreatedAt = now,
                Items = nextItems
            };

            _dbContext.PriceLists.Add(updatedPriceList);
        }

        if (matchedAny)
        {
            await _dbContext.SaveChangesAsync(ct);
        }
    }

    private async Task<string> GenerateUniqueCodeAsync(string contractCode, CancellationToken ct)
    {
        var cleanPrefix = string.IsNullOrWhiteSpace(contractCode) ? "BG" : contractCode.Trim();
        var candidate = cleanPrefix.StartsWith("BG-", StringComparison.OrdinalIgnoreCase)
            ? cleanPrefix
            : $"BG-{cleanPrefix}";

        if (candidate.Length > 45)
        {
            candidate = candidate[..45];
        }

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

    private static Guid? ParseActorId(string? actor)
        => Guid.TryParse(actor, out var id) ? id : null;

    internal static PriceListDto MapToDto(PriceList p)
    {
        return new PriceListDto(
            p.Id,
            p.Code,
            p.Name,
            p.CustomerId,
            p.ContractId,
            p.ServiceCategoryId,
            p.ServiceCategory,
            p.ValidFrom,
            p.ValidTo,
            p.Currency,
            p.Version,
            p.PreviousVersionId,
            p.Status,
            p.Status.ToString(),
            p.IsUsed,
            p.Description,
            p.RejectionReason,
            p.CreatedAt,
            p.UpdatedAt,
            p.Items
                .OrderBy(i => i.ServiceCode)
                .Select(i => new PriceItemDto(
                    i.Id,
                    i.ServiceCatalogItemId,
                    i.UnitOfMeasureId,
                    i.ServiceCode,
                    i.ServiceName,
                    i.Unit,
                    i.UnitPrice,
                    i.VatRate,
                    i.MinQuantity,
                    i.Note))
                .ToList());
    }
}
