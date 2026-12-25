using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Contracts;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.BuildingBlocks.Workflow;
using Qtkd.Modules.Payments.DTOs;
using Qtkd.Modules.Payments.Entities;
using Qtkd.Modules.Payments.Persistence;

namespace Qtkd.Modules.Payments.Services;

public interface IPaymentStatementService
{
    Task<IReadOnlyList<PaymentStatementDto>> GetByContractAsync(Guid contractId, CancellationToken ct = default);
    Task<PaymentStatementDto> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<PaymentCalculationPreviewDto> PreviewAsync(Guid contractId, Guid periodId, Guid actorUserId, CancellationToken ct = default);
    Task<PaymentStatementDto> CreateAsync(
        CreatePaymentStatementRequest request,
        string? actorName = null,
        CancellationToken ct = default,
        Guid? actorUserId = null);
    Task<PaymentStatementDto> ReconcileAsync(Guid id, string confirmationNote, Guid actorUserId, string actorName, CancellationToken ct = default);
    Task<PaymentStatementDto> SubmitAsync(Guid id, Guid actorUserId, string? idempotencyKey, string? comment, CancellationToken ct = default);
    Task<PaymentStatementDto> CancelAsync(Guid id, string reason, Guid actorUserId, string actorName, CancellationToken ct = default);
    Task<PaymentStatementDto> CreateAdjustmentAsync(
        Guid originalStatementId,
        CreatePaymentAdjustmentRequest request,
        Guid actorUserId,
        string? actorName = null,
        CancellationToken ct = default);
}

public sealed class PaymentStatementService :
    IPaymentStatementService,
    IPaymentPeriodUsageChecker,
    IWorkflowEntityStatusSyncHandler
{
    private readonly PaymentsDbContext _dbContext;
    private readonly IContractLookupService _contractLookup;
    private readonly IBillingPeriodLookupService _periodLookup;
    private readonly IPricingUsageTracker? _pricingUsageTracker;
    private readonly IWorkflowSubmissionClient? _workflowClient;
    private readonly IProductionRecordLookupService? _productionRecordLookup;
    private readonly IPricingBillingLookupService? _pricingBillingLookup;
    private readonly PaymentCalculator _calculator;

    public string EntityType => "PaymentStatement";

    public PaymentStatementService(
        PaymentsDbContext dbContext,
        IContractLookupService contractLookup,
        IBillingPeriodLookupService periodLookup,
        IPricingUsageTracker? pricingUsageTracker = null,
        IWorkflowSubmissionClient? workflowClient = null,
        IProductionRecordLookupService? productionRecordLookup = null,
        IPricingBillingLookupService? pricingBillingLookup = null,
        PaymentCalculator? calculator = null)
    {
        _dbContext = dbContext;
        _contractLookup = contractLookup;
        _periodLookup = periodLookup;
        _pricingUsageTracker = pricingUsageTracker;
        _workflowClient = workflowClient;
        _productionRecordLookup = productionRecordLookup;
        _pricingBillingLookup = pricingBillingLookup;
        _calculator = calculator ?? new PaymentCalculator();
    }

    public async Task<IReadOnlyList<PaymentStatementDto>> GetByContractAsync(Guid contractId, CancellationToken ct = default)
    {
        if (contractId == Guid.Empty)
        {
            throw new ValidationAppException(nameof(contractId), "ContractId không được để trống.");
        }

        var list = await _dbContext.Statements
            .AsNoTracking()
            .Include(s => s.Lines)
            .Where(s => s.ContractId == contractId)
            .OrderByDescending(s => s.CreatedAt)
            .ToListAsync(ct);

        var originalLookup = list.ToDictionary(s => s.Id, s => s.StatementNumber);
        return list.Select(s =>
        {
            string? origNumber = null;
            if (s.OriginalStatementId.HasValue)
            {
                originalLookup.TryGetValue(s.OriginalStatementId.Value, out origNumber);
            }
            return MapToDto(s, origNumber);
        }).ToList();
    }

    public async Task<PaymentStatementDto> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        var statement = await _dbContext.Statements
            .AsNoTracking()
            .Include(s => s.Lines)
            .FirstOrDefaultAsync(s => s.Id == id, ct);

        if (statement is null)
        {
            throw new NotFoundException("Bảng thanh toán", id);
        }

        string? origNumber = null;
        if (statement.OriginalStatementId.HasValue)
        {
            origNumber = await _dbContext.Statements
                .AsNoTracking()
                .Where(s => s.Id == statement.OriginalStatementId.Value)
                .Select(s => s.StatementNumber)
                .FirstOrDefaultAsync(ct);
        }

        return MapToDto(statement, origNumber);
    }

    public async Task<PaymentCalculationPreviewDto> PreviewAsync(
        Guid contractId,
        Guid periodId,
        Guid actorUserId,
        CancellationToken ct = default)
    {
        if (contractId == Guid.Empty || periodId == Guid.Empty)
        {
            throw new ValidationAppException("periodId", "Hãy chọn hợp đồng và kỳ thanh toán.");
        }

        if (actorUserId == Guid.Empty)
        {
            throw new UnauthorizedException();
        }

        var contract = await _contractLookup.GetByIdAsync(contractId, ct)
            ?? throw new NotFoundException("Hợp đồng", contractId);

        if (!contract.PaymentOwnerUserId.HasValue || contract.PaymentOwnerUserId == Guid.Empty)
        {
            throw new ConflictException("CONTRACT_ACCOUNTANT_REQUIRED: Hợp đồng chưa có Kế toán phụ trách, chưa thể xem trước bảng thanh toán.");
        }

        if (contract.PaymentOwnerUserId.Value != actorUserId)
        {
            throw new ForbiddenException("Chỉ Kế toán phụ trách hợp đồng mới được xem trước bảng thanh toán.");
        }

        if (!contract.IsApprovedOrActive)
        {
            throw new ConflictException($"Hợp đồng '{contract.Code}' đang ở trạng thái '{contract.Status}', chưa được duyệt hoặc không còn hiệu lực (PAY-01).");
        }

        var period = await _periodLookup.GetByIdAsync(periodId, ct)
            ?? throw new NotFoundException("Kỳ thanh toán", periodId);
        if (period.ContractId != contract.Id)
        {
            throw new ValidationAppException(nameof(periodId), "Kỳ thanh toán không thuộc hợp đồng đã chọn.");
        }
        if (period.ToDate < contract.EffectiveFrom || period.FromDate > contract.EffectiveTo)
        {
            throw new ConflictException($"Kỳ '{period.Name}' nằm ngoài thời hạn hiệu lực của hợp đồng '{contract.Code}' (PAY-01).");
        }
        if (!period.IsClosed)
        {
            throw new ConflictException($"Kỳ '{period.Name}' chưa được chốt (PAY-02). Vui lòng chốt kỳ trước khi xem trước bảng thanh toán.");
        }

        var existingActive = await _dbContext.Statements
            .AsNoTracking()
            .FirstOrDefaultAsync(statement =>
                statement.ContractId == contractId
                && statement.PeriodId == periodId
                && statement.Status != PaymentStatementStatus.Cancelled, ct);
        if (existingActive is not null)
        {
            throw new ConflictException(
                $"Kỳ '{period.Name}' đã có bảng thanh toán đang hoạt động ({existingActive.StatementNumber} - {existingActive.Status}).");
        }

        if (_productionRecordLookup is null || _pricingBillingLookup is null)
        {
            throw new ConflictException("PAYMENT_PREVIEW_DEPENDENCY_NOT_READY: Chưa thể tính xem trước sản lượng và đơn giá.");
        }

        var records = await _productionRecordLookup.GetRecordsForPeriodAsync(contract.Id, period.FromDate, period.ToDate, ct);
        var effectivePrices = await _pricingBillingLookup.GetEffectivePriceItemsAsync(contract.Id, period.FromDate, period.ToDate, ct);
        var requiredServices = await _pricingBillingLookup.GetRequiredBillingServicesAsync(ct);
        var calculation = _calculator.Calculate(records, effectivePrices, requiredServices);

        return new PaymentCalculationPreviewDto(
            period.Id,
            period.PeriodCode,
            period.Name,
            calculation.TotalAmount,
            calculation.VatAmount,
            calculation.GrandTotal,
            calculation.Lines.Select(line => new PaymentLineDto(
                line.Id,
                line.ServiceCode,
                line.ServiceName,
                line.Unit,
                line.UnitPrice,
                line.Quantity,
                line.Amount,
                line.VatRate,
                line.VatAmount,
                line.LineTotal)).ToArray());
    }

    public async Task<PaymentStatementDto> CreateAsync(
        CreatePaymentStatementRequest request,
        string? actorName = null,
        CancellationToken ct = default,
        Guid? actorUserId = null)
    {
        if (request.ContractId == Guid.Empty)
        {
            throw new ValidationAppException(nameof(request.ContractId), "Hợp đồng không được để trống.");
        }

        if (request.PeriodId == Guid.Empty)
        {
            throw new ValidationAppException(nameof(request.PeriodId), "Kỳ thanh toán không được để trống.");
        }

        var contract = await _contractLookup.GetByIdAsync(request.ContractId, ct)
            ?? throw new NotFoundException("Hợp đồng", request.ContractId);

        // TASK-88: Chỉ Kế toán phụ trách hợp đồng được tạo bảng thanh toán
        if (actorUserId.HasValue)
        {
            if (actorUserId.Value == Guid.Empty)
            {
                throw new UnauthorizedException();
            }

            if (!contract.PaymentOwnerUserId.HasValue || contract.PaymentOwnerUserId == Guid.Empty)
            {
                throw new ConflictException("CONTRACT_ACCOUNTANT_REQUIRED: Hợp đồng chưa có Kế toán phụ trách, chưa thể lập bảng thanh toán.");
            }

            if (contract.PaymentOwnerUserId.Value != actorUserId.Value)
            {
                throw new ForbiddenException("Chỉ Kế toán phụ trách hợp đồng mới được lập bảng thanh toán.");
            }
        }

        // PAY-01: Hợp đồng còn hiệu lực
        if (!contract.IsApprovedOrActive)
        {
            throw new ConflictException($"Hợp đồng '{contract.Code}' đang ở trạng thái '{contract.Status}', chưa được duyệt hoặc không còn hiệu lực (PAY-01).");
        }

        var period = await _periodLookup.GetByIdAsync(request.PeriodId, ct)
            ?? throw new NotFoundException("Kỳ thanh toán", request.PeriodId);

        if (period.ContractId != contract.Id)
        {
            throw new ValidationAppException(nameof(request.PeriodId), "Kỳ thanh toán không thuộc hợp đồng đã chọn.");
        }

        if (period.ToDate < contract.EffectiveFrom || period.FromDate > contract.EffectiveTo)
        {
            throw new ConflictException($"Kỳ '{period.Name}' nằm ngoài thời hạn hiệu lực của hợp đồng '{contract.Code}' (PAY-01).");
        }

        // PAY-02: Kỳ phải được chốt trước khi lập bảng thanh toán
        if (!period.IsClosed)
        {
            throw new ConflictException($"Kỳ '{period.Name}' chưa được chốt (PAY-02). Vui lòng chốt kỳ trước khi lập bảng thanh toán.");
        }

        var existingActive = await _dbContext.Statements
            .AsNoTracking()
            .FirstOrDefaultAsync(s =>
                s.ContractId == request.ContractId
                && s.PeriodId == request.PeriodId
                && s.Status != PaymentStatementStatus.Cancelled, ct);

        if (existingActive is not null)
        {
            throw new ConflictException(
                $"Kỳ '{period.Name}' đã có bảng thanh toán đang hoạt động ({existingActive.StatementNumber} - {existingActive.Status}). Hãy hủy bảng chưa duyệt trước nếu muốn lập lại.");
        }

        List<PaymentLine> lines;
        decimal totalAmount;
        decimal vatAmount;
        decimal grandTotal;
        IReadOnlyCollection<Guid>? usedPriceListIds = null;

        if (request.Lines is { Count: > 0 })
        {
            IReadOnlyList<RequiredBillingServiceDto>? requiredServices = null;
            if (_pricingBillingLookup is not null)
            {
                var effectivePrices = await _pricingBillingLookup.GetEffectivePriceItemsAsync(contract.Id, period.FromDate, period.ToDate, ct);
                if (effectivePrices.Count == 0)
                {
                    throw new ConflictException("Hợp đồng chưa có bảng giá đang hiệu lực trong kỳ để lập bảng thanh toán (PAY-01).");
                }
                requiredServices = await _pricingBillingLookup.GetRequiredBillingServicesAsync(ct);
            }

            lines = new List<PaymentLine>(request.Lines.Count);
            foreach (var item in request.Lines)
            {
                if (item.UnitPrice < 0 || item.Quantity < 0)
                {
                    throw new ValidationAppException("Lines", "Đơn giá và số lượng không được âm (PAY-04).");
                }

                var amount = PaymentCalculator.RoundToTenDong(item.UnitPrice * item.Quantity);
                var lineVat = PaymentCalculator.RoundToTenDong(amount * PaymentCalculator.StandardVatRate);
                lines.Add(new PaymentLine
                {
                    Id = Guid.CreateVersion7(),
                    ServiceCode = item.ServiceCode.Trim(),
                    ServiceName = item.ServiceName.Trim(),
                    Unit = item.Unit.Trim(),
                    UnitPrice = item.UnitPrice,
                    Quantity = item.Quantity,
                    Amount = amount,
                    VatRate = PaymentCalculator.StandardVatRate,
                    VatAmount = lineVat,
                    LineTotal = amount + lineVat
                });
            }

            PaymentCalculator.ValidateCalculatedResult(lines, requiredServices, out totalAmount, out vatAmount, out grandTotal);
        }
        else if (_productionRecordLookup is not null && _pricingBillingLookup is not null)
        {
            var records = await _productionRecordLookup.GetRecordsForPeriodAsync(contract.Id, period.FromDate, period.ToDate, ct);
            var effectivePrices = await _pricingBillingLookup.GetEffectivePriceItemsAsync(contract.Id, period.FromDate, period.ToDate, ct);
            var requiredServices = await _pricingBillingLookup.GetRequiredBillingServicesAsync(ct);

            var calculated = _calculator.Calculate(records, effectivePrices, requiredServices);
            lines = calculated.Lines.ToList();
            totalAmount = calculated.TotalAmount;
            vatAmount = calculated.VatAmount;
            grandTotal = calculated.GrandTotal;
            usedPriceListIds = calculated.UsedPriceListIds;
        }
        else
        {
            var fallbackLine = new CreatePaymentLineRequest("CONT", "Nâng hạ / xử lý container", "container", 500000m, 10m);
            var amount = PaymentCalculator.RoundToTenDong(fallbackLine.UnitPrice * fallbackLine.Quantity);
            var lineVat = PaymentCalculator.RoundToTenDong(amount * PaymentCalculator.StandardVatRate);
            lines =
            [
                new PaymentLine
                {
                    Id = Guid.CreateVersion7(),
                    ServiceCode = fallbackLine.ServiceCode,
                    ServiceName = fallbackLine.ServiceName,
                    Unit = fallbackLine.Unit,
                    UnitPrice = fallbackLine.UnitPrice,
                    Quantity = fallbackLine.Quantity,
                    Amount = amount,
                    VatRate = PaymentCalculator.StandardVatRate,
                    VatAmount = lineVat,
                    LineTotal = amount + lineVat
                }
            ];
            PaymentCalculator.ValidateCalculatedResult(lines, null, out totalAmount, out vatAmount, out grandTotal);
        }

        var statementNumber = await GenerateStatementNumberAsync(contract.Code, period.PeriodCode, ct);
        var statement = new PaymentStatement
        {
            Id = Guid.CreateVersion7(),
            StatementNumber = statementNumber,
            ContractId = contract.Id,
            CustomerId = contract.CustomerId,
            PeriodId = period.Id,
            PeriodCode = period.PeriodCode,
            PeriodName = period.Name,
            TotalAmount = totalAmount,
            VatAmount = vatAmount,
            GrandTotal = grandTotal,
            Status = PaymentStatementStatus.Calculated,
            CreatedAt = DateTimeOffset.UtcNow,
            CreatedBy = actorUserId is { } uid && uid != Guid.Empty ? uid : ParseActorId(actorName),
            Lines = lines
        };

        _dbContext.Statements.Add(statement);
        await _dbContext.SaveChangesAsync(ct);

        if (_pricingUsageTracker is not null)
        {
            if (usedPriceListIds is { Count: > 0 })
            {
                await _pricingUsageTracker.MarkPriceListsUsedAsync(usedPriceListIds, ct);
            }
            else
            {
                await _pricingUsageTracker.MarkContractPriceListsUsedAsync(contract.Id, period.FromDate, period.ToDate, ct);
            }
        }

        return MapToDto(statement);
    }

    public async Task<PaymentStatementDto> ReconcileAsync(
        Guid id,
        string confirmationNote,
        Guid actorUserId,
        string actorName,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(confirmationNote))
        {
            throw new ValidationAppException(nameof(confirmationNote), "Bắt buộc nhập ghi chú xác nhận đối soát với khách hàng.");
        }

        var statement = await _dbContext.Statements
            .Include(s => s.Lines)
            .FirstOrDefaultAsync(s => s.Id == id, ct);

        if (statement is null)
        {
            throw new NotFoundException("Bảng thanh toán", id);
        }

        if (statement.Status is not (PaymentStatementStatus.Calculated or PaymentStatementStatus.Draft))
        {
            throw new ConflictException(
                $"Chỉ được đối soát bảng thanh toán ở trạng thái Calculated/Draft. Trạng thái hiện tại: {statement.Status}.");
        }

        var now = DateTimeOffset.UtcNow;
        statement.Status = PaymentStatementStatus.Reconciled;
        statement.ReconciledByUserId = actorUserId;
        statement.ReconciledByName = string.IsNullOrWhiteSpace(actorName) ? "Khai thác" : actorName.Trim();
        statement.ReconciledAt = now;
        statement.CustomerConfirmationNote = confirmationNote.Trim();
        statement.UpdatedAt = now;
        statement.UpdatedBy = actorUserId == Guid.Empty ? null : actorUserId;

        await _dbContext.SaveChangesAsync(ct);
        return MapToDto(statement);
    }

    public async Task<PaymentStatementDto> SubmitAsync(
        Guid id,
        Guid actorUserId,
        string? idempotencyKey,
        string? comment,
        CancellationToken ct = default)
    {
        var statement = await _dbContext.Statements
            .Include(s => s.Lines)
            .FirstOrDefaultAsync(s => s.Id == id, ct);

        if (statement is null)
        {
            throw new NotFoundException("Bảng thanh toán", id);
        }

        if (!statement.IsAdjustment && statement.Status != PaymentStatementStatus.Reconciled)
        {
            throw new ConflictException("Cần Khai thác đối soát với khách hàng trước khi gửi duyệt bảng thanh toán.");
        }

        if (statement.IsAdjustment && statement.Status is not (
            PaymentStatementStatus.Draft
            or PaymentStatementStatus.Calculated
            or PaymentStatementStatus.Reconciled
            or PaymentStatementStatus.RevisionRequested))
        {
            throw new ConflictException($"Hồ sơ điều chỉnh ở trạng thái '{statement.Status}' không thể gửi duyệt.");
        }

        if (_workflowClient is not null)
        {
            var submission = await _workflowClient.SubmitAsync(
                new WorkflowSubmissionRequest(
                    "PaymentStatement",
                    statement.Id,
                    actorUserId,
                    idempotencyKey,
                    comment),
                ct);
            statement.WorkflowInstanceId = submission.WorkflowInstanceId;
        }

        statement.Status = PaymentStatementStatus.Submitted;
        statement.UpdatedAt = DateTimeOffset.UtcNow;
        statement.UpdatedBy = actorUserId == Guid.Empty ? null : actorUserId;

        await _dbContext.SaveChangesAsync(ct);

        string? origNumber = null;
        if (statement.OriginalStatementId.HasValue)
        {
            origNumber = await _dbContext.Statements
                .AsNoTracking()
                .Where(s => s.Id == statement.OriginalStatementId.Value)
                .Select(s => s.StatementNumber)
                .FirstOrDefaultAsync(ct);
        }

        return MapToDto(statement, origNumber);
    }

    /// <summary>
    /// TASK-108 (PAY-05): Tạo hồ sơ điều chỉnh (IsAdjustment = true, tham chiếu OriginalStatementId)
    /// cho bảng thanh toán đã Approved hoặc Signed/Issued; đi qua luồng duyệt dùng chung và không sửa bản gốc.
    /// </summary>
    public async Task<PaymentStatementDto> CreateAdjustmentAsync(
        Guid originalStatementId,
        CreatePaymentAdjustmentRequest request,
        Guid actorUserId,
        string? actorName = null,
        CancellationToken ct = default)
    {
        if (originalStatementId == Guid.Empty)
        {
            throw new ValidationAppException(nameof(originalStatementId), "Mã bảng thanh toán gốc không được để trống.");
        }

        if (string.IsNullOrWhiteSpace(request.Reason))
        {
            throw new ValidationAppException(nameof(request.Reason), "Bắt buộc nhập lý do lập hồ sơ điều chỉnh.");
        }

        var trimmedReason = request.Reason.Trim();
        if (trimmedReason.Length > 1000)
        {
            throw new ValidationAppException(nameof(request.Reason), "Lý do điều chỉnh không được vượt quá 1000 ký tự.");
        }

        var original = await _dbContext.Statements
            .AsNoTracking()
            .Include(s => s.Lines)
            .FirstOrDefaultAsync(s => s.Id == originalStatementId, ct);

        if (original is null)
        {
            throw new NotFoundException("Bảng thanh toán", originalStatementId);
        }

        if (actorUserId != Guid.Empty)
        {
            var contract = await _contractLookup.GetByIdAsync(original.ContractId, ct);
            if (contract is not null
                && contract.PaymentOwnerUserId.HasValue
                && contract.PaymentOwnerUserId.Value != Guid.Empty
                && contract.PaymentOwnerUserId.Value != actorUserId)
            {
                throw new ForbiddenException("Chỉ Kế toán phụ trách hợp đồng mới được tạo hồ sơ điều chỉnh bảng thanh toán.");
            }
        }

        if (original.Status is not (PaymentStatementStatus.Approved or PaymentStatementStatus.Signed or PaymentStatementStatus.Issued))
        {
            throw new ConflictException(
                $"Chỉ được tạo hồ sơ điều chỉnh cho bảng thanh toán đã duyệt (Approved) hoặc đã ký (Signed). Trạng thái hiện tại: {original.Status} (PAY-05).");
        }

        List<PaymentLine> lines;
        if (request.Lines is { Count: > 0 })
        {
            lines = new List<PaymentLine>(request.Lines.Count);
            for (var idx = 0; idx < request.Lines.Count; idx++)
            {
                var lineReq = request.Lines[idx];
                if (string.IsNullOrWhiteSpace(lineReq.ServiceCode))
                {
                    throw new ValidationAppException($"Lines[{idx}].ServiceCode", $"Dòng {idx + 1}: Mã dịch vụ không được để trống.");
                }
                if (lineReq.UnitPrice < 0)
                {
                    throw new ValidationAppException($"Lines[{idx}].UnitPrice", $"Dịch vụ '{lineReq.ServiceCode}': đơn giá không được âm.");
                }
                if (lineReq.Quantity < 0)
                {
                    throw new ValidationAppException($"Lines[{idx}].Quantity", $"Dịch vụ '{lineReq.ServiceCode}': sản lượng không được âm.");
                }

                var amount = RoundToTenDong(lineReq.UnitPrice * lineReq.Quantity);
                var vatAmount = RoundToTenDong(amount * PaymentCalculator.StandardVatRate);
                lines.Add(new PaymentLine
                {
                    Id = Guid.CreateVersion7(),
                    ServiceCode = lineReq.ServiceCode.Trim().ToUpperInvariant(),
                    ServiceName = string.IsNullOrWhiteSpace(lineReq.ServiceName) ? lineReq.ServiceCode.Trim() : lineReq.ServiceName.Trim(),
                    Unit = string.IsNullOrWhiteSpace(lineReq.Unit) ? "Lượt" : lineReq.Unit.Trim(),
                    UnitPrice = lineReq.UnitPrice,
                    Quantity = lineReq.Quantity,
                    Amount = amount,
                    VatRate = PaymentCalculator.StandardVatRate,
                    VatAmount = vatAmount,
                    LineTotal = amount + vatAmount
                });
            }
        }
        else
        {
            lines = original.Lines.Select(l => new PaymentLine
            {
                Id = Guid.CreateVersion7(),
                ServiceCode = l.ServiceCode,
                ServiceName = l.ServiceName,
                Unit = l.Unit,
                UnitPrice = l.UnitPrice,
                Quantity = l.Quantity,
                Amount = l.Amount,
                VatRate = l.VatRate,
                VatAmount = l.VatAmount,
                LineTotal = l.LineTotal
            }).ToList();
        }

        PaymentCalculator.ValidateCalculatedResult(lines, null, out var totalAmount, out var totalVatAmount, out var grandTotal);

        var adjustmentNumber = await GenerateAdjustmentStatementNumberAsync(original.StatementNumber, ct);
        var now = DateTimeOffset.UtcNow;
        var adjustment = new PaymentStatement
        {
            Id = Guid.CreateVersion7(),
            StatementNumber = adjustmentNumber,
            ContractId = original.ContractId,
            CustomerId = original.CustomerId,
            PeriodId = original.PeriodId,
            PeriodCode = original.PeriodCode,
            PeriodName = original.PeriodName,
            TotalAmount = totalAmount,
            VatAmount = totalVatAmount,
            GrandTotal = grandTotal,
            Status = PaymentStatementStatus.Calculated,
            IsAdjustment = true,
            OriginalStatementId = original.Id,
            AdjustmentReason = trimmedReason,
            CreatedAt = now,
            CreatedBy = actorUserId != Guid.Empty ? actorUserId : ParseActorId(actorName),
            Lines = lines
        };

        _dbContext.Statements.Add(adjustment);
        await _dbContext.SaveChangesAsync(ct);

        return MapToDto(adjustment, original.StatementNumber);
    }

    /// <summary>
    /// TASK-92: Hủy bảng thanh toán chưa duyệt (Draft, Calculated, Reconciled) với lý do bắt buộc.
    /// Bảng từ Submitted trở đi không được hủy trực tiếp.
    /// </summary>
    public async Task<PaymentStatementDto> CancelAsync(
        Guid id,
        string reason,
        Guid actorUserId,
        string actorName,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ValidationAppException(nameof(reason), "Bắt buộc nhập lý do hủy bảng thanh toán.");
        }

        var statement = await _dbContext.Statements
            .Include(s => s.Lines)
            .FirstOrDefaultAsync(s => s.Id == id, ct);

        if (statement is null)
        {
            throw new NotFoundException("Bảng thanh toán", id);
        }

        if (statement.Status is not (PaymentStatementStatus.Draft or PaymentStatementStatus.Calculated or PaymentStatementStatus.Reconciled))
        {
            throw new ConflictException(
                $"Chỉ được hủy bảng thanh toán ở trạng thái Nháp (Draft), Đã tính (Calculated) hoặc Đã đối soát (Reconciled). Bảng thanh toán ở trạng thái '{statement.Status}' không thể hủy trực tiếp (cần lập hồ sơ điều chỉnh ở Sprint sau).");
        }

        var now = DateTimeOffset.UtcNow;
        statement.Status = PaymentStatementStatus.Cancelled;
        statement.CancelReason = reason.Trim();
        statement.CancelledAt = now;
        statement.CancelledByUserId = actorUserId;
        statement.CancelledByName = string.IsNullOrWhiteSpace(actorName) ? "Người dùng" : actorName.Trim();
        statement.UpdatedAt = now;
        statement.UpdatedBy = actorUserId == Guid.Empty ? null : actorUserId;

        await _dbContext.SaveChangesAsync(ct);
        return MapToDto(statement);
    }

    public Task<bool> HasActiveStatementForPeriodAsync(Guid periodId, CancellationToken ct = default)
    {
        return _dbContext.Statements
            .AsNoTracking()
            .AnyAsync(s => s.PeriodId == periodId && s.Status != PaymentStatementStatus.Cancelled, ct);
    }

    public async Task SyncOutcomeAsync(Guid entityId, string outcome, Guid actorUserId, string? reason, CancellationToken ct = default)
    {
        var statement = await _dbContext.Statements.FirstOrDefaultAsync(s => s.Id == entityId, ct);
        if (statement is null)
        {
            return;
        }

        statement.Status = outcome switch
        {
            "Approved" => PaymentStatementStatus.Approved,
            "Rejected" => PaymentStatementStatus.Rejected,
            "RevisionRequested" => PaymentStatementStatus.RevisionRequested,
            _ => statement.Status
        };
        statement.UpdatedAt = DateTimeOffset.UtcNow;
        await _dbContext.SaveChangesAsync(ct);
    }

    private static decimal RoundToTenDong(decimal value)
    {
        return Math.Round(value / 10m, 0, MidpointRounding.AwayFromZero) * 10m;
    }

    private async Task<string> GenerateStatementNumberAsync(string contractCode, string periodCode, CancellationToken ct)
    {
        var baseNumber = $"BTT-{contractCode}-{periodCode}";
        if (!await _dbContext.Statements.AnyAsync(s => s.StatementNumber == baseNumber, ct))
        {
            return baseNumber;
        }

        var suffix = 2;
        while (true)
        {
            var candidate = $"{baseNumber}-{suffix}";
            if (!await _dbContext.Statements.AnyAsync(s => s.StatementNumber == candidate, ct))
            {
                return candidate;
            }
            suffix++;
        }
    }

    private async Task<string> GenerateAdjustmentStatementNumberAsync(string originalStatementNumber, CancellationToken ct)
    {
        var seq = 1;
        while (true)
        {
            var candidate = $"{originalStatementNumber}-DC{seq:D2}";
            if (!await _dbContext.Statements.AnyAsync(s => s.StatementNumber == candidate, ct))
            {
                return candidate;
            }
            seq++;
        }
    }

    private static PaymentStatementDto MapToDto(PaymentStatement s) => MapToDto(s, null);

    private static PaymentStatementDto MapToDto(PaymentStatement s, string? originalStatementNumber)
    {
        return new PaymentStatementDto(
            s.Id,
            s.StatementNumber,
            s.ContractId,
            s.CustomerId,
            s.PeriodId,
            s.PeriodCode,
            s.PeriodName,
            s.TotalAmount,
            s.VatAmount,
            s.GrandTotal,
            s.Status,
            s.Status.ToString(),
            s.ReconciledByUserId,
            s.ReconciledByName,
            s.ReconciledAt,
            s.CustomerConfirmationNote,
            s.CancelReason,
            s.CancelledAt,
            s.CancelledByUserId,
            s.CancelledByName,
            s.WorkflowInstanceId,
            s.CreatedAt,
            s.Lines
                .Select(l => new PaymentLineDto(
                    l.Id,
                    l.ServiceCode,
                    l.ServiceName,
                    l.Unit,
                    l.UnitPrice,
                    l.Quantity,
                    l.Amount,
                    l.VatRate,
                    l.VatAmount,
                    l.LineTotal))
                .ToList(),
            s.IsAdjustment,
            s.OriginalStatementId,
            originalStatementNumber,
            s.AdjustmentReason);
    }

    private static Guid? ParseActorId(string? actor)
        => Guid.TryParse(actor, out var id) ? id : null;
}
