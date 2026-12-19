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
    Task<PaymentStatementDto> CreateAsync(CreatePaymentStatementRequest request, string? actorName = null, CancellationToken ct = default);
    Task<PaymentStatementDto> ReconcileAsync(Guid id, string confirmationNote, Guid actorUserId, string actorName, CancellationToken ct = default);
    Task<PaymentStatementDto> SubmitAsync(Guid id, Guid actorUserId, string? idempotencyKey, string? comment, CancellationToken ct = default);
    Task<PaymentStatementDto> CancelAsync(Guid id, string reason, Guid actorUserId, string actorName, CancellationToken ct = default);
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

    public string EntityType => "PaymentStatement";

    public PaymentStatementService(
        PaymentsDbContext dbContext,
        IContractLookupService contractLookup,
        IBillingPeriodLookupService periodLookup,
        IPricingUsageTracker? pricingUsageTracker = null,
        IWorkflowSubmissionClient? workflowClient = null)
    {
        _dbContext = dbContext;
        _contractLookup = contractLookup;
        _periodLookup = periodLookup;
        _pricingUsageTracker = pricingUsageTracker;
        _workflowClient = workflowClient;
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

        return list.Select(MapToDto).ToList();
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

        return MapToDto(statement);
    }

    public async Task<PaymentStatementDto> CreateAsync(
        CreatePaymentStatementRequest request,
        string? actorName = null,
        CancellationToken ct = default)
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

        if (!contract.IsApprovedOrActive)
        {
            throw new ConflictException($"Hợp đồng '{contract.Code}' chưa được duyệt, không thể lập bảng thanh toán.");
        }

        var period = await _periodLookup.GetByIdAsync(request.PeriodId, ct)
            ?? throw new NotFoundException("Kỳ thanh toán", request.PeriodId);

        if (period.ContractId != contract.Id)
        {
            throw new ValidationAppException(nameof(request.PeriodId), "Kỳ thanh toán không thuộc hợp đồng đã chọn.");
        }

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

        var inputLines = request.Lines is { Count: > 0 }
            ? request.Lines
            :
            [
                new CreatePaymentLineRequest("CONT", "Nâng hạ / xử lý container", "container", 500000m, 10m)
            ];

        var lines = new List<PaymentLine>(inputLines.Count);
        foreach (var item in inputLines)
        {
            if (item.UnitPrice < 0 || item.Quantity < 0)
            {
                throw new ValidationAppException("Lines", "Đơn giá và số lượng không được âm.");
            }

            var amount = RoundToTenDong(item.UnitPrice * item.Quantity);
            var lineVat = RoundToTenDong(amount * 0.10m);
            lines.Add(new PaymentLine
            {
                Id = Guid.CreateVersion7(),
                ServiceCode = item.ServiceCode.Trim(),
                ServiceName = item.ServiceName.Trim(),
                Unit = item.Unit.Trim(),
                UnitPrice = item.UnitPrice,
                Quantity = item.Quantity,
                Amount = amount,
                VatRate = 0.10m,
                VatAmount = lineVat,
                LineTotal = amount + lineVat
            });
        }

        var totalAmount = lines.Sum(l => l.Amount);
        var vatAmount = RoundToTenDong(totalAmount * 0.10m);
        var grandTotal = totalAmount + vatAmount;
        if (grandTotal < 0)
        {
            throw new ValidationAppException("GrandTotal", "Tổng tiền bảng thanh toán không được âm (PAY-04).");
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
            CreatedBy = ParseActorId(actorName),
            Lines = lines
        };

        _dbContext.Statements.Add(statement);
        await _dbContext.SaveChangesAsync(ct);

        if (_pricingUsageTracker is not null)
        {
            await _pricingUsageTracker.MarkContractPriceListsUsedAsync(contract.Id, period.FromDate, period.ToDate, ct);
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

        if (statement.Status != PaymentStatementStatus.Reconciled)
        {
            throw new ConflictException("Cần Khai thác đối soát với khách hàng trước khi gửi duyệt bảng thanh toán.");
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

        await _dbContext.SaveChangesAsync(ct);
        return MapToDto(statement);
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

    private static PaymentStatementDto MapToDto(PaymentStatement s)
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
                .ToList());
    }

    private static Guid? ParseActorId(string? actor)
        => Guid.TryParse(actor, out var id) ? id : null;
}
