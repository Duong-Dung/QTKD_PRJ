using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Events;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.BuildingBlocks.Workflow;
using Qtkd.Modules.Contracts.Domain;
using Qtkd.Modules.Contracts.DTOs;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Contracts.Persistence;
using Qtkd.Modules.Contracts.Validators;

namespace Qtkd.Modules.Contracts.Services;

public class AddendumService : IAddendumService
{
    private const int MaxAddendumCodeLength = 30;
    private readonly ContractsDbContext _dbContext;
    private readonly IValidator<CreateAddendumRequest> _createValidator;
    private readonly IValidator<UpdateAddendumRequest> _updateValidator;
    private readonly IWorkflowSubmissionClient? _workflowSubmissionClient;
    private readonly IDomainEventPublisher _eventPublisher;
    private readonly IUserDirectoryLookup? _userDirectoryLookup;
    private readonly TimeProvider _timeProvider;

    public AddendumService(
        ContractsDbContext dbContext,
        IValidator<CreateAddendumRequest>? createValidator = null,
        IWorkflowSubmissionClient? workflowSubmissionClient = null,
        IDomainEventPublisher? eventPublisher = null,
        IUserDirectoryLookup? userDirectoryLookup = null,
        IValidator<UpdateAddendumRequest>? updateValidator = null,
        TimeProvider? timeProvider = null)
    {
        _dbContext = dbContext;
        _createValidator = createValidator ?? new CreateAddendumValidator();
        _updateValidator = updateValidator ?? new UpdateAddendumValidator();
        _workflowSubmissionClient = workflowSubmissionClient;
        _eventPublisher = eventPublisher ?? NoOpDomainEventPublisher.Instance;
        _userDirectoryLookup = userDirectoryLookup;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<IReadOnlyList<ContractAddendumDto>> GetByContractIdAsync(Guid contractId, CancellationToken ct = default)
    {
        var exists = await _dbContext.Contracts.AsNoTracking().AnyAsync(c => c.Id == contractId, ct);
        if (!exists)
        {
            throw new NotFoundException("Hợp đồng", contractId);
        }

        var addenda = await _dbContext.ContractAddenda
            .AsNoTracking()
            .Include(a => a.PriceItems)
            .Where(a => a.ContractId == contractId)
            .OrderBy(a => a.EffectiveFrom)
            .ThenBy(a => a.CreatedAt)
            .ToListAsync(ct);

        return addenda.Select(MapToDto).ToList();
    }

    public async Task<ContractAddendumDto> GetByIdAsync(Guid contractId, Guid addendumId, CancellationToken ct = default)
    {
        var contractExists = await _dbContext.Contracts.AsNoTracking().AnyAsync(c => c.Id == contractId, ct);
        if (!contractExists)
        {
            throw new NotFoundException("Hợp đồng", contractId);
        }

        var addendum = await _dbContext.ContractAddenda
            .AsNoTracking()
            .Include(a => a.PriceItems)
            .FirstOrDefaultAsync(a => a.Id == addendumId && a.ContractId == contractId, ct)
            ?? throw new NotFoundException("Phụ lục hợp đồng", addendumId);

        return MapToDto(addendum);
    }

    public async Task<ContractAddendumDto> CreateAsync(
        Guid contractId,
        CreateAddendumRequest request,
        Guid? actorUserId = null,
        CancellationToken ct = default,
        bool enforceOwnership = false)
    {
        var contract = await _dbContext.Contracts
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == contractId, ct)
            ?? throw new NotFoundException("Hợp đồng", contractId);

        EnsureContractOwnership(contract, actorUserId, enforceOwnership);
        ContractStateMachine.EnsureCanCreateAddendum(contract.Status);

        var validationResult = await _createValidator.ValidateAsync(request, ct);
        ThrowIfValidationFailed(validationResult, "Dữ liệu tạo phụ lục hợp đồng không hợp lệ.");

        var existingAddenda = await LoadActiveAddendaAsync(contractId, excludeAddendumId: null, ct);
        ValidateAddendumDatesAndConflicts(
            contract,
            existingAddenda,
            request.ChangeType,
            request.EffectiveFrom,
            request.NewEffectiveTo);

        var ownerUserId = await ResolveOwnerUserIdAsync(request.OwnerUserId ?? actorUserId, contract.OwnerUserId, ct);

        const int maxCodeAttempts = 3;
        for (var attempt = 0; attempt < maxCodeAttempts; attempt++)
        {
            var code = await GenerateAddendumCodeAsync(contract.Id, contract.Code, ct);
            var addendum = new ContractAddendum
            {
                Id = Guid.CreateVersion7(),
                Code = code,
                ContractId = contract.Id,
                OwnerUserId = ownerUserId,
                ChangeType = request.ChangeType,
                Description = request.Description?.Trim(),
                EffectiveFrom = request.EffectiveFrom,
                NewEffectiveTo = request.ChangeType == AddendumChangeType.ExtendTerm ? request.NewEffectiveTo : null,
                NewPaymentTerms = request.ChangeType == AddendumChangeType.PaymentTerms ? request.NewPaymentTerms?.Trim() : null,
                Status = ContractStatus.Draft,
                CreatedAt = DateTimeOffset.UtcNow,
                CreatedBy = actorUserId,
                PriceItems = BuildAddendumPriceItems(request.ChangeType, request.PriceItems)
            };

            _dbContext.ContractAddenda.Add(addendum);
            try
            {
                await _dbContext.SaveChangesAsync(ct);
                return MapToDto(addendum);
            }
            catch (DbUpdateException ex) when (IsUniqueCodeViolation(ex) && attempt < maxCodeAttempts - 1)
            {
                _dbContext.Entry(addendum).State = EntityState.Detached;
            }
            catch (DbUpdateException ex) when (IsUniqueCodeViolation(ex))
            {
                throw new ConflictException("Xung đột sinh mã phụ lục hợp đồng. Vui lòng thử lại.");
            }
        }

        throw new ConflictException("Không thể sinh mã phụ lục hợp đồng duy nhất.");
    }

    public async Task<ContractAddendumDto> UpdateAsync(
        Guid contractId,
        Guid addendumId,
        UpdateAddendumRequest request,
        Guid? actorUserId = null,
        CancellationToken ct = default,
        bool enforceOwnership = false)
    {
        var contract = await _dbContext.Contracts
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == contractId, ct)
            ?? throw new NotFoundException("Hợp đồng", contractId);

        ContractStateMachine.EnsureCanCreateAddendum(contract.Status);

        var addendum = await _dbContext.ContractAddenda
            .Include(a => a.PriceItems)
            .FirstOrDefaultAsync(a => a.Id == addendumId && a.ContractId == contractId, ct)
            ?? throw new NotFoundException("Phụ lục hợp đồng", addendumId);

        EnsureAddendumOwnership(contract, addendum, actorUserId, enforceOwnership);
        ContractStateMachine.EnsureCanEdit(addendum.Status, "Phụ lục hợp đồng");

        var validationResult = await _updateValidator.ValidateAsync(request, ct);
        ThrowIfValidationFailed(validationResult, "Dữ liệu cập nhật phụ lục hợp đồng không hợp lệ.");

        var otherAddenda = await LoadActiveAddendaAsync(contractId, addendumId, ct);
        ValidateAddendumDatesAndConflicts(
            contract,
            otherAddenda,
            request.ChangeType,
            request.EffectiveFrom,
            request.NewEffectiveTo);

        addendum.ChangeType = request.ChangeType;
        addendum.Description = request.Description?.Trim();
        addendum.EffectiveFrom = request.EffectiveFrom;
        addendum.NewEffectiveTo = request.ChangeType == AddendumChangeType.ExtendTerm ? request.NewEffectiveTo : null;
        addendum.NewPaymentTerms = request.ChangeType == AddendumChangeType.PaymentTerms ? request.NewPaymentTerms?.Trim() : null;
        addendum.UpdatedBy = actorUserId;

        if (addendum.PriceItems.Count > 0)
        {
            _dbContext.Set<ContractAddendumPriceItem>().RemoveRange(addendum.PriceItems);
            addendum.PriceItems.Clear();
        }
        foreach (var item in BuildAddendumPriceItems(request.ChangeType, request.PriceItems))
        {
            item.AddendumId = addendum.Id;
            _dbContext.Set<ContractAddendumPriceItem>().Add(item);
            addendum.PriceItems.Add(item);
        }

        try
        {
            await _dbContext.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("Phụ lục hợp đồng đã được cập nhật bởi phiên khác. Vui lòng tải lại và thử lại.");
        }

        return MapToDto(addendum);
    }

    public async Task DeleteAsync(
        Guid contractId,
        Guid addendumId,
        Guid? actorUserId = null,
        CancellationToken ct = default,
        bool enforceOwnership = false)
    {
        var contract = await _dbContext.Contracts
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == contractId, ct)
            ?? throw new NotFoundException("Hợp đồng", contractId);

        var addendum = await _dbContext.ContractAddenda
            .Include(a => a.Attachments)
            .FirstOrDefaultAsync(a => a.Id == addendumId && a.ContractId == contractId, ct)
            ?? throw new NotFoundException("Phụ lục hợp đồng", addendumId);

        EnsureAddendumOwnership(contract, addendum, actorUserId, enforceOwnership);
        ContractStateMachine.EnsureCanDelete(addendum.Status, "Phụ lục hợp đồng");

        if (addendum.Attachments.Count > 0)
        {
            _dbContext.ContractAttachments.RemoveRange(addendum.Attachments);
        }

        _dbContext.ContractAddenda.Remove(addendum);

        try
        {
            await _dbContext.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("Phụ lục hợp đồng đã bị thay đổi bởi phiên khác. Vui lòng tải lại và thử lại.");
        }
    }

    public async Task<ContractAddendumDto> SubmitAsync(
        Guid contractId,
        Guid addendumId,
        SubmitContractRequest? request = null,
        Guid? actorUserId = null,
        string? idempotencyKey = null,
        CancellationToken ct = default,
        bool enforceOwnership = false)
    {
        var normalizedKey = NormalizeIdempotencyKey(idempotencyKey);
        var normalizedComment = NormalizeComment(request?.Comment);

        var contract = await _dbContext.Contracts
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == contractId, ct)
            ?? throw new NotFoundException("Hợp đồng", contractId);

        ContractStateMachine.EnsureCanCreateAddendum(contract.Status);

        var addendum = await _dbContext.ContractAddenda
            .FirstOrDefaultAsync(a => a.Id == addendumId && a.ContractId == contractId, ct)
            ?? throw new NotFoundException("Phụ lục hợp đồng", addendumId);

        EnsureAddendumOwnership(contract, addendum, actorUserId, enforceOwnership);

        var effectiveActorId = await ResolveOwnerUserIdAsync(actorUserId ?? request?.ActorUserId, addendum.OwnerUserId, ct);

        if (addendum.Status == ContractStatus.UnderReview
            && normalizedKey != null
            && _workflowSubmissionClient != null)
        {
            var replay = await _workflowSubmissionClient.FindByIdempotencyKeyAsync(
                effectiveActorId, normalizedKey, "Addendum", addendum.Id, ct);
            if (replay != null)
            {
                return MapToDto(addendum);
            }
        }

        ContractStateMachine.EnsureCanSubmit(addendum.Status, "Phụ lục hợp đồng");

        var otherAddenda = await LoadActiveAddendaAsync(contractId, addendum.Id, ct);
        ValidateAddendumDatesAndConflicts(
            contract,
            otherAddenda,
            addendum.ChangeType,
            addendum.EffectiveFrom,
            addendum.NewEffectiveTo);

        var hasAttachment = await _dbContext.ContractAttachments
            .AsNoTracking()
            .AnyAsync(a => a.ContractId == contractId && a.AddendumId == addendumId, ct);
        if (!hasAttachment)
        {
            throw new UnprocessableEntityException(
                "Phụ lục hợp đồng chưa đáp ứng điều kiện gửi phê duyệt.",
                ["Phụ lục hợp đồng phải có ít nhất một tệp văn bản scan đính kèm trước khi gửi duyệt."]);
        }

        if (_workflowSubmissionClient == null)
        {
            throw new UnprocessableEntityException(
                "Dịch vụ Workflow chưa được cấu hình để tiếp nhận trình duyệt phụ lục.",
                ["Thiếu IWorkflowSubmissionClient trong container DI."]);
        }

        var previousStatus = addendum.Status;

        ContractStateMachine.Transition(addendum, ContractStatus.Submitted);
        ContractStateMachine.Transition(addendum, ContractStatus.UnderReview);
        addendum.UpdatedBy = effectiveActorId == Guid.Empty ? null : effectiveActorId;

        var wfResult = await _workflowSubmissionClient.SubmitAsync(
            new WorkflowSubmissionRequest("Addendum", addendum.Id, effectiveActorId, normalizedKey, normalizedComment),
            ct);

        try
        {
            await _dbContext.SaveChangesAsync(ct);
        }
        catch (Exception ex)
        {
            if (!wfResult.IsIdempotentReplay)
            {
                await _workflowSubmissionClient.RollbackSubmissionAsync(
                    wfResult.WorkflowInstanceId, effectiveActorId, normalizedKey, CancellationToken.None);
            }

            if (ex is DbUpdateConcurrencyException)
            {
                throw new ConflictException("Phụ lục hợp đồng đã bị thay đổi bởi phiên khác trong lúc gửi duyệt. Vui lòng thử lại.");
            }

            throw;
        }

        await _eventPublisher.PublishAsync(
            new AddendumStatusChangedEvent(
                addendum.Id,
                addendum.ContractId,
                addendum.Code,
                previousStatus.ToString(),
                addendum.Status.ToString(),
                effectiveActorId == Guid.Empty ? null : effectiveActorId,
                normalizedComment,
                DateTimeOffset.UtcNow),
            ct);

        return MapToDto(addendum);
    }

    public async Task<EffectiveContractTermsDto> GetEffectiveTermsAsync(Guid contractId, CancellationToken ct = default)
    {
        var contract = await _dbContext.Contracts
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == contractId, ct)
            ?? throw new NotFoundException("Hợp đồng", contractId);

        var effectiveAddenda = await _dbContext.ContractAddenda
            .AsNoTracking()
            .Include(a => a.PriceItems)
            .Where(a => a.ContractId == contractId
                        && (a.Status == ContractStatus.Approved || a.Status == ContractStatus.Active))
            .OrderBy(a => a.EffectiveFrom)
            .ThenBy(a => a.CreatedAt)
            .ToListAsync(ct);

        var effectiveTo = contract.EffectiveTo;
        var paymentTerms = contract.PaymentTerms;
        var serviceTerms = contract.ServiceTerms;
        var priceChangeNotes = new List<string>();

        foreach (var addendum in effectiveAddenda)
        {
            if (addendum.ChangeType == AddendumChangeType.ExtendTerm && addendum.NewEffectiveTo.HasValue)
            {
                if (addendum.NewEffectiveTo.Value > effectiveTo)
                {
                    effectiveTo = addendum.NewEffectiveTo.Value;
                }
            }
            else if (addendum.ChangeType == AddendumChangeType.PaymentTerms && !string.IsNullOrWhiteSpace(addendum.NewPaymentTerms))
            {
                paymentTerms = addendum.NewPaymentTerms;
            }
            else if (addendum.ChangeType == AddendumChangeType.AddService && !string.IsNullOrWhiteSpace(addendum.Description))
            {
                serviceTerms = string.IsNullOrWhiteSpace(serviceTerms)
                    ? addendum.Description
                    : $"{serviceTerms}\n[{addendum.Code}] {addendum.Description}";
            }
            else if (addendum.ChangeType == AddendumChangeType.PriceChange && !string.IsNullOrWhiteSpace(addendum.Description))
            {
                priceChangeNotes.Add($"[{addendum.Code}] ({addendum.EffectiveFrom:yyyy-MM-dd}) {addendum.Description}");
            }
        }

        return new EffectiveContractTermsDto
        {
            ContractId = contract.Id,
            ContractCode = contract.Code,
            EffectiveFrom = contract.EffectiveFrom,
            EffectiveTo = effectiveTo,
            PaymentTerms = paymentTerms,
            ServiceTerms = serviceTerms,
            PriceChangeNotes = priceChangeNotes,
            AppliedAddendumCodes = effectiveAddenda.Select(a => a.Code).ToList(),
            AppliedAddenda = effectiveAddenda.Select(MapToDto).ToList()
        };
    }

    private async Task<List<ContractAddendum>> LoadActiveAddendaAsync(
        Guid contractId,
        Guid? excludeAddendumId,
        CancellationToken ct)
    {
        return await _dbContext.ContractAddenda
            .AsNoTracking()
            .Where(a => a.ContractId == contractId
                        && (!excludeAddendumId.HasValue || a.Id != excludeAddendumId.Value)
                        && a.Status != ContractStatus.Rejected
                        && a.Status != ContractStatus.Cancelled)
            .OrderBy(a => a.EffectiveFrom)
            .ThenBy(a => a.CreatedAt)
            .ToListAsync(ct);
    }

    private static void ValidateAddendumDatesAndConflicts(
        Contract contract,
        IReadOnlyList<ContractAddendum> existingAddenda,
        AddendumChangeType changeType,
        DateOnly effectiveFrom,
        DateOnly? newEffectiveTo)
    {
        if (effectiveFrom < contract.EffectiveFrom)
        {
            throw new UnprocessableEntityException(
                "Ngày hiệu lực của phụ lục không hợp lệ.",
                [$"Ngày bắt đầu hiệu lực phụ lục ({effectiveFrom:yyyy-MM-dd}) không được nhỏ hơn ngày bắt đầu hợp đồng ({contract.EffectiveFrom:yyyy-MM-dd})."]);
        }

        var approvedEffectiveTo = ResolveCurrentEffectiveEndDate(contract, existingAddenda, includePendingExtensions: false);
        var projectedEffectiveTo = ResolveCurrentEffectiveEndDate(contract, existingAddenda, includePendingExtensions: true);

        if (changeType == AddendumChangeType.ExtendTerm)
        {
            if (!newEffectiveTo.HasValue || newEffectiveTo.Value <= projectedEffectiveTo)
            {
                throw new UnprocessableEntityException(
                    "Ngày kết thúc gia hạn không hợp lệ.",
                    [$"Ngày kết thúc mới phải lớn hơn ngày kết thúc hiệu lực hiện tại ({projectedEffectiveTo:yyyy-MM-dd})."]);
            }

            if (effectiveFrom > projectedEffectiveTo.AddDays(1))
            {
                throw new UnprocessableEntityException(
                    "Ngày bắt đầu hiệu lực phụ lục gia hạn tạo khoảng trống thời gian.",
                    [$"Ngày hiệu lực ({effectiveFrom:yyyy-MM-dd}) không được vượt quá {projectedEffectiveTo.AddDays(1):yyyy-MM-dd}."]);
            }
        }
        else if (effectiveFrom > approvedEffectiveTo)
        {
            throw new UnprocessableEntityException(
                "Ngày hiệu lực của phụ lục nằm ngoài thời hạn hợp đồng.",
                [$"Ngày hiệu lực phụ lục ({effectiveFrom:yyyy-MM-dd}) vượt quá thời hạn hiệu lực hiện tại ({approvedEffectiveTo:yyyy-MM-dd})."]);
        }

        foreach (var existing in existingAddenda)
        {
            if (effectiveFrom == existing.EffectiveFrom)
            {
                throw new ConflictException(
                    $"Ngày hiệu lực phụ lục ({effectiveFrom:yyyy-MM-dd}) bị trùng với phụ lục '{existing.Code}'.");
            }

            if (changeType == AddendumChangeType.ExtendTerm
                && existing.ChangeType == AddendumChangeType.ExtendTerm
                && existing.NewEffectiveTo.HasValue
                && newEffectiveTo.HasValue)
            {
                var existingStart = existing.EffectiveFrom;
                var existingEnd = existing.NewEffectiveTo.Value;
                var newStart = effectiveFrom;
                var newEnd = newEffectiveTo.Value;

                // Cho phép nối tiếp bắt đầu đúng ngày kết thúc cũ (newStart >= existingEnd), chặn chồng lấn (newStart < existingEnd)
                if (newStart < existingEnd && existingStart < newEnd)
                {
                    throw new ConflictException(
                        $"Thời gian gia hạn phụ lục ({newStart:yyyy-MM-dd}..{newEnd:yyyy-MM-dd}) bị chồng lấn với phụ lục '{existing.Code}' ({existingStart:yyyy-MM-dd}..{existingEnd:yyyy-MM-dd}).");
                }
            }
        }
    }

    private static DateOnly ResolveCurrentEffectiveEndDate(
        Contract contract,
        IReadOnlyList<ContractAddendum> addenda,
        bool includePendingExtensions)
    {
        var effectiveTo = contract.EffectiveTo;
        foreach (var addendum in addenda)
        {
            var isEligibleStatus = includePendingExtensions
                ? addendum.Status != ContractStatus.Rejected && addendum.Status != ContractStatus.Cancelled
                : addendum.Status == ContractStatus.Approved || addendum.Status == ContractStatus.Active;

            if (isEligibleStatus
                && addendum.ChangeType == AddendumChangeType.ExtendTerm
                && addendum.NewEffectiveTo.HasValue
                && addendum.NewEffectiveTo.Value > effectiveTo)
            {
                effectiveTo = addendum.NewEffectiveTo.Value;
            }
        }

        return effectiveTo;
    }

    private async Task<string> GenerateAddendumCodeAsync(Guid contractId, string contractCode, CancellationToken ct)
    {
        var existingCodes = await _dbContext.ContractAddenda
            .AsNoTracking()
            .Where(a => a.ContractId == contractId)
            .Select(a => a.Code)
            .ToListAsync(ct);

        var maxSeq = 0;
        foreach (var code in existingCodes)
        {
            var lastDash = code.LastIndexOf('-');
            if (lastDash >= 0 && lastDash < code.Length - 1
                && int.TryParse(code[(lastDash + 1)..], out var parsedSeq)
                && parsedSeq > maxSeq)
            {
                maxSeq = parsedSeq;
            }
        }

        var nextSeq = Math.Max(maxSeq, existingCodes.Count) + 1;
        string candidate;
        do
        {
            var suffix = nextSeq.ToString("D2");
            var maxBaseLen = MaxAddendumCodeLength - "PL--".Length - suffix.Length;
            var baseContractPart = contractCode.Length > maxBaseLen ? contractCode[..maxBaseLen] : contractCode;
            candidate = $"PL-{baseContractPart}-{suffix}";
            nextSeq++;
        }
        while (existingCodes.Contains(candidate, StringComparer.OrdinalIgnoreCase)
               || await _dbContext.ContractAddenda.AsNoTracking().AnyAsync(a => a.Code.ToLower() == candidate.ToLower(), ct));

        return candidate;
    }

    private async Task<Guid> ResolveOwnerUserIdAsync(Guid? preferredUserId, Guid fallbackUserId, CancellationToken ct)
    {
        var candidate = preferredUserId is { } p && p != Guid.Empty
            ? p
            : fallbackUserId != Guid.Empty
                ? fallbackUserId
                : (Guid?)null;

        if (_userDirectoryLookup != null)
        {
            var resolved = await _userDirectoryLookup.ResolveValidActorOrDefaultAsync(candidate, ct);
            if (resolved.HasValue)
            {
                return resolved.Value;
            }
        }

        return candidate ?? Guid.Empty;
    }

    private static void EnsureContractOwnership(Contract contract, Guid? actorUserId, bool enforceOwnership)
    {
        if (!enforceOwnership)
        {
            return;
        }

        if (!actorUserId.HasValue || actorUserId.Value == Guid.Empty || contract.OwnerUserId != actorUserId.Value)
        {
            throw new ForbiddenException("Bạn không có quyền tạo phụ lục cho hợp đồng không thuộc quyền phụ trách của mình.");
        }
    }

    private static void EnsureAddendumOwnership(
        Contract contract,
        ContractAddendum addendum,
        Guid? actorUserId,
        bool enforceOwnership)
    {
        if (!enforceOwnership)
        {
            return;
        }

        if (!actorUserId.HasValue
            || actorUserId.Value == Guid.Empty
            || (addendum.OwnerUserId != actorUserId.Value && contract.OwnerUserId != actorUserId.Value))
        {
            throw new ForbiddenException("Bạn không có quyền thao tác trên phụ lục hợp đồng không thuộc quyền phụ trách của mình.");
        }
    }

    private static void ThrowIfValidationFailed(ValidationResult validationResult, string message)
    {
        if (validationResult.IsValid)
        {
            return;
        }

        var errors = validationResult.Errors
            .GroupBy(e => e.PropertyName)
            .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).ToArray());
        throw new ValidationAppException(errors, message);
    }

    private static string? NormalizeIdempotencyKey(string? idempotencyKey)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey))
        {
            return null;
        }

        var trimmed = idempotencyKey.Trim();
        if (trimmed.Length > 100)
        {
            throw new ValidationAppException("Idempotency-Key", "Idempotency-Key không được vượt quá 100 ký tự.");
        }

        return trimmed;
    }

    private static string? NormalizeComment(string? comment)
    {
        if (string.IsNullOrWhiteSpace(comment))
        {
            return null;
        }

        var trimmed = comment.Trim();
        if (trimmed.Length > 1000)
        {
            throw new ValidationAppException(nameof(SubmitContractRequest.Comment), "Ghi chú trình duyệt không được vượt quá 1000 ký tự.");
        }

        return trimmed;
    }

    private static bool IsUniqueCodeViolation(DbUpdateException ex)
    {
        var inner = ex.InnerException;
        while (inner != null)
        {
            if (inner.Message.Contains("uq_contract_addenda_code", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            inner = inner.InnerException;
        }

        return ex.Message.Contains("uq_contract_addenda_code", StringComparison.OrdinalIgnoreCase);
    }

    private static List<ContractAddendumPriceItem> BuildAddendumPriceItems(
        AddendumChangeType changeType,
        IReadOnlyList<CreateAddendumPriceItemRequest>? items)
    {
        if (changeType != AddendumChangeType.PriceChange || items is null || items.Count == 0)
        {
            return [];
        }

        var result = new List<ContractAddendumPriceItem>(items.Count);
        var seenCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var idx = 0; idx < items.Count; idx++)
        {
            var item = items[idx];
            var normalizedCode = item.ServiceCode?.Trim().ToUpperInvariant() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(normalizedCode))
            {
                throw new ValidationAppException($"PriceItems[{idx}].ServiceCode", $"Dòng giá {idx + 1}: Mã dịch vụ không được để trống.");
            }
            if (!seenCodes.Add(normalizedCode))
            {
                throw new ValidationAppException($"PriceItems[{idx}].ServiceCode", $"Mã dịch vụ '{normalizedCode}' bị trùng trong phụ lục.");
            }
            if (item.NewUnitPrice < 0)
            {
                throw new ValidationAppException($"PriceItems[{idx}].NewUnitPrice", $"Dịch vụ '{normalizedCode}': đơn giá mới không được âm.");
            }

            result.Add(new ContractAddendumPriceItem
            {
                Id = Guid.CreateVersion7(),
                ServiceCode = normalizedCode,
                ServiceName = string.IsNullOrWhiteSpace(item.ServiceName) ? normalizedCode : item.ServiceName.Trim(),
                Unit = string.IsNullOrWhiteSpace(item.Unit) ? string.Empty : item.Unit.Trim(),
                NewUnitPrice = item.NewUnitPrice,
                CreatedAt = DateTimeOffset.UtcNow
            });
        }

        return result;
    }

    internal static ContractAddendumDto MapToDto(ContractAddendum a) => new()
    {
        Id = a.Id,
        Code = a.Code,
        ContractId = a.ContractId,
        OwnerUserId = a.OwnerUserId,
        ChangeType = a.ChangeType,
        Description = a.Description,
        EffectiveFrom = a.EffectiveFrom,
        NewEffectiveTo = a.NewEffectiveTo,
        NewPaymentTerms = a.NewPaymentTerms,
        Status = a.Status,
        IsApplied = a.IsApplied,
        AppliedAt = a.AppliedAt,
        CreatedAt = a.CreatedAt,
        UpdatedAt = a.UpdatedAt,
        PriceItems = a.PriceItems
            .OrderBy(p => p.ServiceCode)
            .Select(p => new AddendumPriceItemDto
            {
                Id = p.Id,
                ServiceCode = p.ServiceCode,
                ServiceName = p.ServiceName,
                Unit = p.Unit,
                NewUnitPrice = p.NewUnitPrice
            })
            .ToList()
    };
}
