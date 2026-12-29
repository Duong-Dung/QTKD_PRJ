using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Common;
using Qtkd.BuildingBlocks.Events;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.BuildingBlocks.Workflow;
using Qtkd.Modules.Contracts.Domain;
using Qtkd.Modules.Contracts.DTOs;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Contracts.Persistence;
using Qtkd.Modules.Contracts.Validators;
using Qtkd.Modules.Customers.DTOs;
using Qtkd.Modules.Customers.Entities;
using Qtkd.Modules.Customers.Services;
using Qtkd.Modules.Identity.Persistence;

namespace Qtkd.Modules.Contracts.Services;

public class ContractService : IContractService
{
    private readonly ContractsDbContext _dbContext;
    private readonly ICustomerService _customerService;
    private readonly IContractCodeGenerator _codeGenerator;
    private readonly IValidator<CreateContractRequest> _createValidator;
    private readonly IValidator<UpdateContractRequest> _updateValidator;
    private readonly IWorkflowSubmissionClient? _workflowSubmissionClient;
    private readonly IDomainEventPublisher _eventPublisher;
    private readonly IUserDirectoryLookup? _userDirectoryLookup;
    private readonly IdentityDbContext? _identityDb;
    private readonly TimeProvider _timeProvider;

    public ContractService(
        ContractsDbContext dbContext,
        ICustomerService customerService,
        IContractCodeGenerator codeGenerator,
        IValidator<CreateContractRequest> createValidator,
        IValidator<UpdateContractRequest>? updateValidator = null,
        IWorkflowSubmissionClient? workflowSubmissionClient = null,
        IDomainEventPublisher? eventPublisher = null,
        IUserDirectoryLookup? userDirectoryLookup = null,
        IdentityDbContext? identityDb = null,
        TimeProvider? timeProvider = null)
    {
        _dbContext = dbContext;
        _customerService = customerService;
        _codeGenerator = codeGenerator;
        _createValidator = createValidator;
        _updateValidator = updateValidator ?? new UpdateContractValidator();
        _workflowSubmissionClient = workflowSubmissionClient;
        _eventPublisher = eventPublisher ?? NoOpDomainEventPublisher.Instance;
        _userDirectoryLookup = userDirectoryLookup;
        _identityDb = identityDb;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<ContractDto> CreateDraftAsync(CreateContractRequest request, CancellationToken ct = default)
    {
        var validationResult = await _createValidator.ValidateAsync(request, ct);
        ThrowIfValidationFailed(validationResult, "Dữ liệu tạo hợp đồng nháp không hợp lệ.");

        var customer = await GetRequiredActiveCustomerAsync(request.CustomerId, ct);

        string code;
        if (string.IsNullOrWhiteSpace(request.Code))
        {
            code = await _codeGenerator.GenerateCodeAsync(request.EffectiveFrom, ct);
        }
        else
        {
            code = request.Code.Trim();
            var codeExists = await _dbContext.Contracts
                .AnyAsync(c => c.Code.ToLower() == code.ToLower(), ct);
            if (codeExists)
            {
                throw new ConflictException($"Mã hợp đồng '{code}' đã tồn tại trong hệ thống.");
            }
        }

        var ownerUserId = await ResolveActorOrOwnerAsync(request.OwnerUserId, null, ct);

        var contract = new Contract
        {
            Id = Guid.CreateVersion7(),
            Code = code,
            CustomerId = customer.Id,
            Title = request.Title.Trim(),
            ContractType = NormalizeContractType(request.ContractType),
            EffectiveFrom = request.EffectiveFrom,
            EffectiveTo = request.EffectiveTo,
            ContractValue = request.ContractValue,
            Currency = string.IsNullOrWhiteSpace(request.Currency) ? "VND" : request.Currency.Trim().ToUpperInvariant(),
            PaymentTerms = request.PaymentTerms?.Trim(),
            ServiceTerms = request.ServiceTerms?.Trim(),
            Status = ContractStatus.Draft,
            OwnerUserId = ownerUserId,
            CreatedAt = DateTimeOffset.UtcNow
        };

        _dbContext.Contracts.Add(contract);
        await _dbContext.SaveChangesAsync(ct);

        return MapToDto(contract, customer);
    }

    /// <summary>Chỉ truy vấn đọc; không làm thay đổi trạng thái hợp đồng.</summary>
    public async Task<PagedResult<ContractDto>> GetPagedAsync(GetContractsQuery query, CancellationToken ct = default)
    {
        if (query.PageIndex < 1)
            throw new ValidationAppException(nameof(query.PageIndex), "PageIndex phải lớn hơn hoặc bằng 1.");
        if (query.PageSize < 1 || query.PageSize > 100)
            throw new ValidationAppException(nameof(query.PageSize), "PageSize phải từ 1 đến 100.");
        if (query.EffectiveFrom.HasValue && query.EffectiveTo.HasValue &&
            query.EffectiveFrom.Value > query.EffectiveTo.Value)
            throw new ValidationAppException(nameof(query.EffectiveTo), "EffectiveTo phải lớn hơn hoặc bằng EffectiveFrom.");
        if (query.Status.HasValue && !Enum.IsDefined(query.Status.Value))
            throw new ValidationAppException(nameof(query.Status), "Trạng thái hợp đồng không hợp lệ.");

        var contracts = _dbContext.Contracts.AsNoTracking().AsQueryable();
        if (query.Status.HasValue)
            contracts = contracts.Where(c => c.Status == query.Status.Value);
        if (query.CustomerId.HasValue)
            contracts = contracts.Where(c => c.CustomerId == query.CustomerId.Value);
        if (query.OwnerUserId.HasValue)
            contracts = contracts.Where(c => c.OwnerUserId == query.OwnerUserId.Value);
        if (query.EffectiveFrom.HasValue)
            contracts = contracts.Where(c => c.EffectiveFrom >= query.EffectiveFrom.Value);
        if (query.EffectiveTo.HasValue)
            contracts = contracts.Where(c => c.EffectiveTo <= query.EffectiveTo.Value);

        var keyword = query.Keyword?.Trim().ToLower();
        if (!string.IsNullOrEmpty(keyword))
            contracts = contracts.Where(c => c.Code.ToLower().Contains(keyword) ||
                                              c.Title.ToLower().Contains(keyword));

        var totalCount = await contracts.CountAsync(ct);
        var items = await contracts
            .OrderByDescending(c => c.CreatedAt)
            .ThenBy(c => c.Id)
            .Skip((query.PageIndex - 1) * query.PageSize)
            .Take(query.PageSize)
            .ToListAsync(ct);

        var customerCache = new Dictionary<Guid, CustomerDto?>();
        var ownerIds = items
            .Where(c => c.PaymentOwnerUserId.HasValue)
            .Select(c => c.PaymentOwnerUserId!.Value)
            .Distinct()
            .ToList();
        var ownerMap = _identityDb is not null && ownerIds.Count > 0
            ? await _identityDb.Users
                .AsNoTracking()
                .Where(u => ownerIds.Contains(u.Id))
                .ToDictionaryAsync(u => u.Id, u => (u.FullName, u.Username), ct)
            : new Dictionary<Guid, (string FullName, string Username)>();

        var result = new List<ContractDto>(items.Count);
        foreach (var contract in items)
        {
            if (!customerCache.TryGetValue(contract.CustomerId, out var customer))
            {
                customer = await TryGetCustomerAsync(contract.CustomerId, ct);
                customerCache[contract.CustomerId] = customer;
            }
            (string FullName, string Username)? ownerInfo =
                contract.PaymentOwnerUserId.HasValue && ownerMap.TryGetValue(contract.PaymentOwnerUserId.Value, out var info)
                    ? info
                    : null;
            result.Add(MapToDto(contract, customer, ownerInfo));
        }
        return new PagedResult<ContractDto>(result, query.PageIndex, query.PageSize, totalCount);
    }

    public async Task<ContractDto> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        var contract = await _dbContext.Contracts
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == id, ct);

        if (contract == null)
        {
            throw new NotFoundException("Hợp đồng", id);
        }

        var customer = await TryGetCustomerAsync(contract.CustomerId, ct);
        (string FullName, string Username)? ownerInfo = null;
        if (_identityDb is not null && contract.PaymentOwnerUserId.HasValue)
        {
            var user = await _identityDb.Users
                .AsNoTracking()
                .Where(u => u.Id == contract.PaymentOwnerUserId.Value)
                .Select(u => new { u.FullName, u.Username })
                .FirstOrDefaultAsync(ct);
            if (user is not null)
            {
                ownerInfo = (user.FullName, user.Username);
            }
        }
        return MapToDto(contract, customer, ownerInfo);
    }

    public async Task<ContractDto> UpdateAsync(
        Guid id,
        UpdateContractRequest request,
        Guid? actorUserId = null,
        CancellationToken ct = default,
        bool enforceOwnership = false)
    {
        var contract = await _dbContext.Contracts
            .FirstOrDefaultAsync(c => c.Id == id, ct)
            ?? throw new NotFoundException("Hợp đồng", id);

        EnsureActorCanAccess(contract, actorUserId, enforceOwnership);
        ContractStateMachine.EnsureCanEdit(contract.Status);

        var validationResult = await _updateValidator.ValidateAsync(request, ct);
        ThrowIfValidationFailed(validationResult, "Dữ liệu cập nhật hợp đồng không hợp lệ.");

        if (request.OwnerUserId.HasValue && request.OwnerUserId.Value != Guid.Empty)
        {
            contract.OwnerUserId = await ResolveActorOrOwnerAsync(request.OwnerUserId.Value, contract.OwnerUserId, ct);
        }

        contract.Title = request.Title.Trim();
        if (!string.IsNullOrWhiteSpace(request.ContractType))
        {
            contract.ContractType = request.ContractType.Trim();
        }
        contract.EffectiveFrom = request.EffectiveFrom;
        contract.EffectiveTo = request.EffectiveTo;
        contract.ContractValue = request.ContractValue;
        contract.Currency = string.IsNullOrWhiteSpace(request.Currency) ? "VND" : request.Currency.Trim().ToUpperInvariant();
        contract.PaymentTerms = request.PaymentTerms?.Trim();
        contract.ServiceTerms = request.ServiceTerms?.Trim();
        contract.UpdatedBy = actorUserId;

        try
        {
            await _dbContext.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("Hợp đồng đã được cập nhật bởi phiên khác. Vui lòng tải lại và thử lại.");
        }

        var customer = await TryGetCustomerAsync(contract.CustomerId, ct);
        return MapToDto(contract, customer);
    }

    public async Task DeleteAsync(
        Guid id,
        Guid? actorUserId = null,
        CancellationToken ct = default,
        bool enforceOwnership = false)
    {
        var contract = await _dbContext.Contracts
            .Include(c => c.Attachments)
            .Include(c => c.Addenda)
            .FirstOrDefaultAsync(c => c.Id == id, ct)
            ?? throw new NotFoundException("Hợp đồng", id);

        EnsureActorCanAccess(contract, actorUserId, enforceOwnership);
        ContractStateMachine.EnsureCanDelete(contract.Status);

        if (contract.Addenda.Count > 0)
        {
            throw new ConflictException("Không thể xóa hợp đồng đã phát sinh phụ lục.");
        }

        var hasRevisions = await _dbContext.Contracts
            .AsNoTracking()
            .AnyAsync(c => c.RevisionOfContractId == id, ct);
        if (hasRevisions)
        {
            throw new ConflictException("Không thể xóa hợp đồng đang được tham chiếu bởi phiên bản chỉnh sửa khác.");
        }

        if (contract.Attachments.Count > 0)
        {
            _dbContext.ContractAttachments.RemoveRange(contract.Attachments);
        }

        _dbContext.Contracts.Remove(contract);

        try
        {
            await _dbContext.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("Hợp đồng đã bị thay đổi bởi phiên khác. Vui lòng tải lại và thử lại.");
        }
    }

    public async Task<ContractSubmitResultDto> SubmitAsync(
        Guid id,
        SubmitContractRequest? request = null,
        Guid? actorUserId = null,
        string? idempotencyKey = null,
        CancellationToken ct = default,
        bool enforceOwnership = false)
    {
        var normalizedKey = NormalizeIdempotencyKey(idempotencyKey);
        var normalizedComment = NormalizeComment(request?.Comment);

        var contract = await _dbContext.Contracts
            .FirstOrDefaultAsync(c => c.Id == id, ct)
            ?? throw new NotFoundException("Hợp đồng", id);

        EnsureActorCanAccess(contract, actorUserId, enforceOwnership);

        var effectiveActorId = await ResolveActorOrOwnerAsync(actorUserId ?? request?.ActorUserId, contract.OwnerUserId, ct);

        if (contract.Status == ContractStatus.UnderReview
            && normalizedKey != null
            && _workflowSubmissionClient != null)
        {
            var replay = await _workflowSubmissionClient.FindByIdempotencyKeyAsync(
                effectiveActorId, normalizedKey, "Contract", contract.Id, ct);
            if (replay != null)
            {
                var replayCustomer = await TryGetCustomerAsync(contract.CustomerId, ct);
                return new ContractSubmitResultDto
                {
                    Contract = MapToDto(contract, replayCustomer),
                    WorkflowInstanceId = replay.WorkflowInstanceId,
                    CurrentStepOrder = replay.CurrentStepOrder,
                    CurrentAssigneeUserId = replay.CurrentAssigneeUserId,
                    IsIdempotentReplay = true
                };
            }
        }

        ContractStateMachine.EnsureCanSubmit(contract.Status);

        // Kiểm tra đầy đủ điều kiện CTR-02 trước khi chuyển trạng thái
        var missingConditions = new List<string>();
        var customer = await TryGetCustomerAsync(contract.CustomerId, ct);
        if (customer == null)
        {
            missingConditions.Add("Khách hàng liên kết với hợp đồng không tồn tại (CTR-02).");
        }
        else if (customer.Status != CustomerStatus.Active)
        {
            missingConditions.Add(
                $"Khách hàng '{customer.Name}' ({customer.Code}) đang ở trạng thái {customer.Status}, phải ở trạng thái Active mới được gửi duyệt (CTR-02).");
        }

        if (contract.EffectiveFrom == default || contract.EffectiveTo == default || contract.EffectiveTo <= contract.EffectiveFrom)
        {
            missingConditions.Add("Thời gian hiệu lực hợp đồng không hợp lệ: EffectiveTo phải lớn hơn EffectiveFrom (CTR-02).");
        }

        var hasAttachment = await _dbContext.ContractAttachments
            .AsNoTracking()
            .AnyAsync(a => a.ContractId == contract.Id && a.AddendumId == null, ct);
        if (!hasAttachment)
        {
            missingConditions.Add("Hợp đồng phải có ít nhất một tệp đính kèm bắt buộc trước khi gửi duyệt (CTR-02).");
        }

        if (missingConditions.Count > 0)
        {
            throw new UnprocessableEntityException(
                "Hợp đồng chưa đáp ứng đủ điều kiện gửi phê duyệt (CTR-02).",
                missingConditions);
        }

        if (_workflowSubmissionClient == null)
        {
            throw new UnprocessableEntityException(
                "Dịch vụ Workflow chưa được cấu hình để tiếp nhận trình duyệt hợp đồng.",
                ["Thiếu IWorkflowSubmissionClient trong container DI."]);
        }

        var previousStatus = contract.Status;
        ContractStateMachine.Transition(contract, ContractStatus.Submitted);
        ContractStateMachine.Transition(contract, ContractStatus.UnderReview);
        contract.CancelledReason = null;
        contract.CancelledAt = null;
        contract.UpdatedBy = effectiveActorId == Guid.Empty ? null : effectiveActorId;

        var wfResult = await _workflowSubmissionClient.SubmitAsync(
            new WorkflowSubmissionRequest("Contract", contract.Id, effectiveActorId, normalizedKey, normalizedComment),
            ct);

        if (wfResult.IsIdempotentReplay)
        {
            var latestContract = await _dbContext.Contracts
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == contract.Id, ct) ?? contract;
            return new ContractSubmitResultDto
            {
                Contract = MapToDto(latestContract, customer),
                WorkflowInstanceId = wfResult.WorkflowInstanceId,
                CurrentStepOrder = wfResult.CurrentStepOrder,
                CurrentAssigneeUserId = wfResult.CurrentAssigneeUserId,
                IsIdempotentReplay = true
            };
        }

        try
        {
            await _dbContext.SaveChangesAsync(ct);
        }
        catch (Exception ex)
        {
            await _workflowSubmissionClient.RollbackSubmissionAsync(
                wfResult.WorkflowInstanceId, effectiveActorId, normalizedKey, CancellationToken.None);

            if (ex is DbUpdateConcurrencyException)
            {
                throw new ConflictException("Hợp đồng đã bị thay đổi bởi phiên khác trong lúc gửi duyệt. Vui lòng thử lại.");
            }

            throw;
        }

        await _eventPublisher.PublishAsync(
            new ContractStatusChangedEvent(
                contract.Id,
                contract.Code,
                previousStatus.ToString(),
                contract.Status.ToString(),
                effectiveActorId == Guid.Empty ? null : effectiveActorId,
                normalizedComment,
                DateTimeOffset.UtcNow),
            ct);

        return new ContractSubmitResultDto
        {
            Contract = MapToDto(contract, customer),
            WorkflowInstanceId = wfResult.WorkflowInstanceId,
            CurrentStepOrder = wfResult.CurrentStepOrder,
            CurrentAssigneeUserId = wfResult.CurrentAssigneeUserId,
            IsIdempotentReplay = wfResult.IsIdempotentReplay
        };
    }

    public async Task<ContractDto> ExtendAsync(
        Guid id,
        ExtendContractRequest request,
        Guid? actorUserId = null,
        CancellationToken ct = default,
        bool enforceOwnership = false)
    {
        if (request == null)
        {
            throw new ValidationAppException(nameof(request), "Dữ liệu gia hạn hợp đồng không được để trống.");
        }

        var reason = request.Reason?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ValidationAppException(nameof(request.Reason), "Bắt buộc nhập lý do gia hạn hợp đồng.");
        }

        if (reason.Length > 500)
        {
            throw new ValidationAppException(nameof(request.Reason), "Lý do gia hạn không được vượt quá 500 ký tự.");
        }

        var contract = await _dbContext.Contracts
            .FirstOrDefaultAsync(c => c.Id == id, ct)
            ?? throw new NotFoundException("Hợp đồng", id);

        EnsureActorCanAccess(contract, actorUserId, enforceOwnership);
        ContractStateMachine.EnsureCanExtend(contract.Status);

        if (request.NewEffectiveTo <= contract.EffectiveTo)
        {
            throw new ValidationAppException(
                nameof(request.NewEffectiveTo),
                $"Ngày kết thúc mới ({request.NewEffectiveTo:yyyy-MM-dd}) phải lớn hơn ngày kết thúc hiện tại ({contract.EffectiveTo:yyyy-MM-dd}).");
        }

        var previousStatus = contract.Status;
        var now = _timeProvider.GetUtcNow();
        var businessToday = DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(7)).DateTime);

        contract.EffectiveTo = request.NewEffectiveTo;
        contract.ExtendedReason = reason;
        contract.ExtendedAt = now;
        contract.UpdatedAt = now;
        contract.UpdatedBy = actorUserId == Guid.Empty ? null : actorUserId;

        if (contract.Status == ContractStatus.Expired && request.NewEffectiveTo >= businessToday)
        {
            ContractStateMachine.Transition(contract, ContractStatus.Active);
        }

        try
        {
            await _dbContext.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("Hợp đồng đã được cập nhật bởi phiên khác. Vui lòng tải lại và thử lại.");
        }

        if (previousStatus != contract.Status)
        {
            await _eventPublisher.PublishAsync(
                new ContractStatusChangedEvent(
                    contract.Id,
                    contract.Code,
                    previousStatus.ToString(),
                    contract.Status.ToString(),
                    actorUserId == Guid.Empty ? null : actorUserId,
                    reason,
                    now),
                ct);
        }

        var customer = await TryGetCustomerAsync(contract.CustomerId, ct);
        return MapToDto(contract, customer);
    }

    public async Task<ContractDto> CancelAsync(
        Guid id,
        CancelContractRequest request,
        Guid? actorUserId = null,
        CancellationToken ct = default,
        bool enforceOwnership = false)
    {
        if (request == null)
        {
            throw new ValidationAppException(nameof(request), "Dữ liệu hủy hợp đồng không được để trống.");
        }

        var reason = request.Reason?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ValidationAppException(nameof(request.Reason), "Bắt buộc nhập lý do hủy hợp đồng (CTR-06).");
        }

        if (reason.Length > 500)
        {
            throw new ValidationAppException(nameof(request.Reason), "Lý do hủy hợp đồng không được vượt quá 500 ký tự.");
        }

        var contract = await _dbContext.Contracts
            .FirstOrDefaultAsync(c => c.Id == id, ct)
            ?? throw new NotFoundException("Hợp đồng", id);

        EnsureActorCanAccess(contract, actorUserId, enforceOwnership);
        ContractStateMachine.EnsureCanCancel(contract.Status);

        var previousStatus = contract.Status;
        var now = _timeProvider.GetUtcNow();

        ContractStateMachine.Transition(contract, ContractStatus.Cancelled);
        contract.CancelledReason = reason;
        contract.CancelledAt = now;
        contract.UpdatedAt = now;
        contract.UpdatedBy = actorUserId == Guid.Empty ? null : actorUserId;

        try
        {
            await _dbContext.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("Hợp đồng đã được cập nhật bởi phiên khác. Vui lòng tải lại và thử lại.");
        }

        await _eventPublisher.PublishAsync(
            new ContractStatusChangedEvent(
                contract.Id,
                contract.Code,
                previousStatus.ToString(),
                contract.Status.ToString(),
                actorUserId == Guid.Empty ? null : actorUserId,
                reason,
                now),
            ct);

        var customer = await TryGetCustomerAsync(contract.CustomerId, ct);
        return MapToDto(contract, customer);
    }

    private static void EnsureActorCanAccess(Contract contract, Guid? actorUserId, bool enforceOwnership)
    {
        if (!enforceOwnership)
        {
            return;
        }

        if (!actorUserId.HasValue || actorUserId.Value == Guid.Empty || contract.OwnerUserId != actorUserId.Value)
        {
            throw new ForbiddenException("Bạn không có quyền thao tác trên hợp đồng không thuộc quyền phụ trách của mình.");
        }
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

    private async Task<CustomerDto> GetRequiredActiveCustomerAsync(Guid customerId, CancellationToken ct)
    {
        CustomerDto customer;
        try
        {
            customer = await _customerService.GetByIdAsync(customerId, ct);
        }
        catch (NotFoundException)
        {
            throw new NotFoundException($"Khách hàng với ID '{customerId}' không tồn tại trong hệ thống.");
        }

        if (customer.Status != CustomerStatus.Active)
        {
            throw new ConflictException(
                $"Khách hàng '{customer.Name}' ({customer.Code}) đang trong trạng thái tạm ngưng (Suspended), không thể tạo hợp đồng mới.");
        }

        return customer;
    }

    private async Task<CustomerDto?> TryGetCustomerAsync(Guid customerId, CancellationToken ct)
    {
        try
        {
            return await _customerService.GetByIdAsync(customerId, ct);
        }
        catch (NotFoundException)
        {
            return null;
        }
    }

    private async Task<Guid> ResolveActorOrOwnerAsync(Guid? preferredUserId, Guid? fallbackOwnerId, CancellationToken ct)
    {
        var candidate = preferredUserId is { } p && p != Guid.Empty
            ? p
            : fallbackOwnerId is { } f && f != Guid.Empty
                ? f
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

    private static string? NormalizeContractType(string? contractType) =>
        string.IsNullOrWhiteSpace(contractType) ? null : contractType.Trim();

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

    internal static ContractDto MapToDto(
        Contract c,
        CustomerDto? customer = null,
        (string FullName, string Username)? paymentOwner = null)
    {
        return new ContractDto
        {
            Id = c.Id,
            Code = c.Code,
            CustomerId = c.CustomerId,
            CustomerName = customer?.Name,
            CustomerCode = customer?.Code,
            Title = c.Title,
            ContractType = c.ContractType,
            EffectiveFrom = c.EffectiveFrom,
            EffectiveTo = c.EffectiveTo,
            ContractValue = c.ContractValue,
            Currency = c.Currency,
            PaymentTerms = c.PaymentTerms,
            ServiceTerms = c.ServiceTerms,
            Status = c.Status,
            OwnerUserId = c.OwnerUserId,
            PaymentOwnerUserId = c.PaymentOwnerUserId,
            PaymentOwnerName = paymentOwner?.FullName,
            PaymentOwnerUsername = paymentOwner?.Username,
            RevisionOfContractId = c.RevisionOfContractId,
            CancelledReason = c.CancelledReason,
            CancelledAt = c.CancelledAt,
            ExtendedReason = c.ExtendedReason,
            ExtendedAt = c.ExtendedAt,
            CreatedAt = c.CreatedAt,
            UpdatedAt = c.UpdatedAt,
            CreatedBy = c.CreatedBy,
            UpdatedBy = c.UpdatedBy
        };
    }
}
