using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Contracts;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Production.DTOs;
using Qtkd.Modules.Production.Entities;
using Qtkd.Modules.Production.Persistence;

namespace Qtkd.Modules.Production.Services;

public interface IProductionPeriodService
{
    Task<IReadOnlyList<BillingPeriodDto>> GetByContractAsync(Guid contractId, CancellationToken ct = default);
    Task<BillingPeriodDto> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<BillingPeriodOverlapResult> CheckOverlapAsync(
        Guid contractId,
        DateOnly fromDate,
        DateOnly toDate,
        Guid? excludeId = null,
        CancellationToken ct = default);
    Task<BillingPeriodDto> CreateAsync(CreateBillingPeriodRequest request, string? actorName = null, CancellationToken ct = default);
    Task<BillingPeriodDto> CloseAsync(Guid id, Guid? actorUserId, string? actorName, CancellationToken ct = default);
    Task<BillingPeriodDto> UnlockAsync(Guid id, string reason, Guid actorUserId, string actorName, CancellationToken ct = default);
}

public sealed class ProductionPeriodService : IProductionPeriodService, IBillingPeriodLookupService
{
    private readonly ProductionDbContext _dbContext;
    private readonly IContractLookupService _contractLookup;
    private readonly IPaymentPeriodUsageChecker? _paymentUsageChecker;

    public ProductionPeriodService(
        ProductionDbContext dbContext,
        IContractLookupService contractLookup,
        IPaymentPeriodUsageChecker? paymentUsageChecker = null)
    {
        _dbContext = dbContext;
        _contractLookup = contractLookup;
        _paymentUsageChecker = paymentUsageChecker;
    }

    public async Task<IReadOnlyList<BillingPeriodDto>> GetByContractAsync(Guid contractId, CancellationToken ct = default)
    {
        if (contractId == Guid.Empty)
        {
            throw new ValidationAppException(nameof(contractId), "ContractId không được để trống.");
        }

        var periods = await _dbContext.Periods
            .AsNoTracking()
            .Include(p => p.UnlockLogs)
            .Where(p => p.ContractId == contractId)
            .OrderByDescending(p => p.FromDate)
            .ThenByDescending(p => p.CreatedAt)
            .ToListAsync(ct);

        return periods.Select(MapToDto).ToList();
    }

    public async Task<BillingPeriodDto> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        var period = await _dbContext.Periods
            .AsNoTracking()
            .Include(p => p.UnlockLogs)
            .FirstOrDefaultAsync(p => p.Id == id, ct);

        if (period is null)
        {
            throw new NotFoundException("Kỳ thanh toán", id);
        }

        return MapToDto(period);
    }

    public async Task<BillingPeriodOverlapResult> CheckOverlapAsync(
        Guid contractId,
        DateOnly fromDate,
        DateOnly toDate,
        Guid? excludeId = null,
        CancellationToken ct = default)
    {
        if (fromDate > toDate)
        {
            return new BillingPeriodOverlapResult(false, "Ngày bắt đầu kỳ lớn hơn ngày kết thúc kỳ.", []);
        }

        var conflicts = await _dbContext.Periods
            .AsNoTracking()
            .Include(p => p.UnlockLogs)
            .Where(p =>
                p.ContractId == contractId
                && (!excludeId.HasValue || p.Id != excludeId.Value)
                && p.FromDate <= toDate
                && fromDate <= p.ToDate)
            .OrderBy(p => p.FromDate)
            .ToListAsync(ct);

        if (conflicts.Count == 0)
        {
            return new BillingPeriodOverlapResult(false, null, []);
        }

        var dtos = conflicts.Select(MapToDto).ToList();
        return new BillingPeriodOverlapResult(
            true,
            $"Kỳ ({fromDate:dd/MM/yyyy} - {toDate:dd/MM/yyyy}) bị chồng thời gian với kỳ: {string.Join(", ", dtos.Select(c => $"{c.Name} ({c.FromDate:dd/MM/yyyy}-{c.ToDate:dd/MM/yyyy})"))}.",
            dtos);
    }

    public async Task<BillingPeriodDto> CreateAsync(CreateBillingPeriodRequest request, string? actorName = null, CancellationToken ct = default)
    {
        if (request.ContractId == Guid.Empty)
        {
            throw new ValidationAppException(nameof(request.ContractId), "Hợp đồng không được để trống.");
        }

        if (string.IsNullOrWhiteSpace(request.Name))
        {
            throw new ValidationAppException(nameof(request.Name), "Tên kỳ thanh toán không được để trống.");
        }

        if (request.FromDate > request.ToDate)
        {
            throw new ValidationAppException(nameof(request.ToDate), "Từ ngày không được lớn hơn Đến ngày.");
        }

        var contract = await _contractLookup.GetByIdAsync(request.ContractId, ct);
        if (contract is null)
        {
            throw new NotFoundException("Hợp đồng", request.ContractId);
        }

        if (!contract.IsApprovedOrActive)
        {
            throw new ConflictException($"Hợp đồng '{contract.Code}' chưa được duyệt, không thể tạo kỳ thanh toán.");
        }

        if (request.FromDate < contract.EffectiveFrom || request.ToDate > contract.EffectiveTo)
        {
            throw new ValidationAppException(
                nameof(request.FromDate),
                $"Thời gian kỳ phải nằm trong hiệu lực hợp đồng ({contract.EffectiveFrom:dd/MM/yyyy} - {contract.EffectiveTo:dd/MM/yyyy}).");
        }

        var overlap = await CheckOverlapAsync(request.ContractId, request.FromDate, request.ToDate, ct: ct);
        if (overlap.HasOverlap)
        {
            throw new ConflictException(overlap.Message ?? "Kỳ thanh toán bị chồng thời gian với kỳ khác của hợp đồng.");
        }

        var periodCode = string.IsNullOrWhiteSpace(request.PeriodCode)
            ? await GeneratePeriodCodeAsync(request.ContractId, request.FromDate, ct)
            : request.PeriodCode.Trim();

        var duplicateCode = await _dbContext.Periods.AnyAsync(
            p => p.ContractId == request.ContractId && p.PeriodCode.ToLower() == periodCode.ToLower(),
            ct);
        if (duplicateCode)
        {
            throw new ConflictException($"Mã kỳ '{periodCode}' đã tồn tại trên hợp đồng này.");
        }

        var entity = new ProductionPeriod
        {
            Id = Guid.CreateVersion7(),
            ContractId = request.ContractId,
            PeriodCode = periodCode,
            Name = request.Name.Trim(),
            FromDate = request.FromDate,
            ToDate = request.ToDate,
            Status = BillingPeriodStatus.Open,
            IsLocked = false,
            CreatedAt = DateTimeOffset.UtcNow,
            CreatedBy = ParseActorId(actorName)
        };

        _dbContext.Periods.Add(entity);
        await _dbContext.SaveChangesAsync(ct);

        return MapToDto(entity);
    }

    public async Task<BillingPeriodDto> CloseAsync(Guid id, Guid? actorUserId, string? actorName, CancellationToken ct = default)
    {
        var period = await _dbContext.Periods
            .Include(p => p.UnlockLogs)
            .FirstOrDefaultAsync(p => p.Id == id, ct);

        if (period is null)
        {
            throw new NotFoundException("Kỳ thanh toán", id);
        }

        if (period.Status == BillingPeriodStatus.Closed)
        {
            throw new ConflictException($"Kỳ '{period.Name}' đã được chốt trước đó.");
        }

        period.Status = BillingPeriodStatus.Closed;
        period.IsLocked = true;
        period.LockedAt = DateTimeOffset.UtcNow;
        period.LockedBy = string.IsNullOrWhiteSpace(actorName) ? "Khai thác" : actorName;
        period.ClosedByUserId = actorUserId;
        period.UpdatedAt = DateTimeOffset.UtcNow;
        period.UpdatedBy = actorUserId;

        await _dbContext.SaveChangesAsync(ct);
        return MapToDto(period);
    }

    public async Task<BillingPeriodDto> UnlockAsync(
        Guid id,
        string reason,
        Guid actorUserId,
        string actorName,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ValidationAppException(nameof(reason), "Bắt buộc nhập lý do mở khóa kỳ thanh toán.");
        }

        var period = await _dbContext.Periods
            .Include(p => p.UnlockLogs)
            .FirstOrDefaultAsync(p => p.Id == id, ct);

        if (period is null)
        {
            throw new NotFoundException("Kỳ thanh toán", id);
        }

        if (period.Status != BillingPeriodStatus.Closed)
        {
            throw new ConflictException($"Kỳ '{period.Name}' đang ở trạng thái Mở, không cần mở khóa.");
        }

        if (_paymentUsageChecker is not null && await _paymentUsageChecker.HasActiveStatementForPeriodAsync(period.Id, ct))
        {
            throw new ConflictException(
                "Không thể mở khóa kỳ vì đã tồn tại bảng thanh toán đang hoạt động cho kỳ này. Hãy hủy bảng thanh toán trước.");
        }

        var now = DateTimeOffset.UtcNow;
        var unlockLog = new BillingPeriodUnlockLog
        {
            Id = Guid.CreateVersion7(),
            PeriodId = period.Id,
            UnlockedByUserId = actorUserId,
            UnlockedByName = string.IsNullOrWhiteSpace(actorName) ? "Hệ thống" : actorName.Trim(),
            UnlockedAt = now,
            Reason = reason.Trim()
        };

        period.Status = BillingPeriodStatus.Open;
        period.IsLocked = false;
        period.UpdatedAt = now;
        period.UpdatedBy = actorUserId == Guid.Empty ? null : actorUserId;
        _dbContext.UnlockLogs.Add(unlockLog);

        await _dbContext.SaveChangesAsync(ct);
        return MapToDto(period);
    }

    async Task<BillingPeriodLookupDto?> IBillingPeriodLookupService.GetByIdAsync(Guid periodId, CancellationToken ct)
    {
        var p = await _dbContext.Periods
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == periodId, ct);

        if (p is null)
        {
            return null;
        }

        return new BillingPeriodLookupDto(
            p.Id,
            p.ContractId,
            p.PeriodCode,
            p.Name,
            p.FromDate,
            p.ToDate,
            p.Status == BillingPeriodStatus.Closed);
    }

    private async Task<string> GeneratePeriodCodeAsync(Guid contractId, DateOnly fromDate, CancellationToken ct)
    {
        var baseCode = $"{fromDate:yyyy-MM}";
        if (!await _dbContext.Periods.AnyAsync(p => p.ContractId == contractId && p.PeriodCode == baseCode, ct))
        {
            return baseCode;
        }

        var suffix = 2;
        while (true)
        {
            var candidate = $"{baseCode}-{suffix}";
            if (!await _dbContext.Periods.AnyAsync(p => p.ContractId == contractId && p.PeriodCode == candidate, ct))
            {
                return candidate;
            }
            suffix++;
        }
    }

    private static BillingPeriodDto MapToDto(ProductionPeriod p)
    {
        return new BillingPeriodDto(
            p.Id,
            p.ContractId,
            p.PeriodCode,
            p.Name,
            p.FromDate,
            p.ToDate,
            p.Status,
            p.Status.ToString(),
            p.IsLocked,
            p.LockedAt,
            p.LockedBy,
            p.CreatedAt,
            p.UnlockLogs
                .OrderByDescending(l => l.UnlockedAt)
                .Select(l => new BillingPeriodUnlockLogDto(l.Id, l.UnlockedByUserId, l.UnlockedByName, l.UnlockedAt, l.Reason))
                .ToList());
    }

    private static Guid? ParseActorId(string? actor)
        => Guid.TryParse(actor, out var id) ? id : null;
}
