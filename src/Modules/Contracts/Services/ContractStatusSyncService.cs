using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Events;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.BuildingBlocks.Workflow;
using Qtkd.Modules.Contracts.Domain;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Contracts.Persistence;

namespace Qtkd.Modules.Contracts.Services;

/// <summary>
/// Đồng bộ trạng thái Hợp đồng / Phụ lục theo kết quả phê duyệt từ Workflow (TASK-54).
/// </summary>
public class ContractStatusSyncService : IContractStatusSyncService
{
    private const int MaxCancelledReasonLength = 500;
    private const int MaxSyncReasonLength = 1000;
    private readonly ContractsDbContext _dbContext;
    private readonly IDomainEventPublisher _eventPublisher;
    private readonly IAddendumApplicationService? _addendumApplicationService;
    private readonly TimeProvider _timeProvider;

    public ContractStatusSyncService(
        ContractsDbContext dbContext,
        IDomainEventPublisher? eventPublisher = null,
        IAddendumApplicationService? addendumApplicationService = null,
        TimeProvider? timeProvider = null)
    {
        _dbContext = dbContext;
        _eventPublisher = eventPublisher ?? NoOpDomainEventPublisher.Instance;
        _addendumApplicationService = addendumApplicationService;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task SyncStatusAsync(WorkflowOutcomeSyncRequest request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.EntityType))
        {
            throw new ValidationAppException(nameof(request.EntityType), "Loại hồ sơ không được để trống.");
        }

        var targetStatus = ParseOutcomeStatus(request.Outcome);
        var trimmedReason = request.Reason?.Trim();
        if (targetStatus is ContractStatus.Rejected or ContractStatus.RevisionRequested
            && string.IsNullOrWhiteSpace(trimmedReason))
        {
            throw new ValidationAppException(
                nameof(request.Reason),
                "Bắt buộc nhập lý do khi từ chối hoặc yêu cầu chỉnh sửa hồ sơ.");
        }

        if (!string.IsNullOrEmpty(trimmedReason) && trimmedReason.Length > MaxSyncReasonLength)
        {
            throw new ValidationAppException(
                nameof(request.Reason),
                $"Lý do xử lý không được vượt quá {MaxSyncReasonLength} ký tự.");
        }

        if (string.Equals(request.EntityType, "Contract", StringComparison.OrdinalIgnoreCase))
        {
            await SyncContractAsync(request, targetStatus, trimmedReason, ct);
            return;
        }

        if (string.Equals(request.EntityType, "Addendum", StringComparison.OrdinalIgnoreCase))
        {
            await SyncAddendumAsync(request, targetStatus, trimmedReason, ct);
            return;
        }

        throw new ValidationAppException(
            nameof(request.EntityType),
            $"Loại hồ sơ '{request.EntityType}' không được hỗ trợ đồng bộ bởi module Contracts.");
    }

    private async Task SyncContractAsync(
        WorkflowOutcomeSyncRequest request,
        ContractStatus targetStatus,
        string? trimmedReason,
        CancellationToken ct)
    {
        var contract = await _dbContext.Contracts
            .FirstOrDefaultAsync(c => c.Id == request.EntityId, ct)
            ?? throw new NotFoundException("Hợp đồng", request.EntityId);

        var previousStatus = contract.Status;
        ContractStateMachine.Transition(contract, targetStatus);

        var truncatedReason = trimmedReason is null
            ? null
            : trimmedReason.Length > MaxCancelledReasonLength
                ? trimmedReason[..MaxCancelledReasonLength]
                : trimmedReason;

        if (targetStatus == ContractStatus.Approved)
        {
            contract.CancelledReason = null;
            contract.CancelledAt = null;

            // Nếu đã đến ngày bắt đầu hiệu lực (theo giờ Việt Nam), chuyển ngay Approved -> Active
            var businessNow = _timeProvider.GetUtcNow().ToOffset(TimeSpan.FromHours(7));
            var today = DateOnly.FromDateTime(businessNow.DateTime);
            if (contract.EffectiveFrom <= today && contract.EffectiveTo >= today)
            {
                ContractStateMachine.Transition(contract, ContractStatus.Active);
            }
        }
        else if (targetStatus == ContractStatus.Rejected)
        {
            contract.CancelledReason = truncatedReason;
            contract.CancelledAt = DateTimeOffset.UtcNow;
        }
        else if (targetStatus == ContractStatus.RevisionRequested)
        {
            contract.CancelledReason = truncatedReason;
            contract.CancelledAt = null;
        }

        contract.UpdatedBy = request.ActorUserId == Guid.Empty ? null : request.ActorUserId;

        try
        {
            await _dbContext.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("Hợp đồng đã được cập nhật bởi phiên xử lý khác. Vui lòng thử lại.");
        }

        await _eventPublisher.PublishAsync(
            new ContractStatusChangedEvent(
                contract.Id,
                contract.Code,
                previousStatus.ToString(),
                contract.Status.ToString(),
                request.ActorUserId == Guid.Empty ? null : request.ActorUserId,
                trimmedReason,
                DateTimeOffset.UtcNow),
            ct);
    }

    private async Task SyncAddendumAsync(
        WorkflowOutcomeSyncRequest request,
        ContractStatus targetStatus,
        string? trimmedReason,
        CancellationToken ct)
    {
        var addendum = await _dbContext.ContractAddenda
            .FirstOrDefaultAsync(a => a.Id == request.EntityId, ct)
            ?? throw new NotFoundException("Phụ lục hợp đồng", request.EntityId);

        var previousStatus = addendum.Status;
        ContractStateMachine.Transition(addendum, targetStatus);
        addendum.UpdatedBy = request.ActorUserId == Guid.Empty ? null : request.ActorUserId;

        try
        {
            await _dbContext.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("Phụ lục hợp đồng đã được cập nhật bởi phiên xử lý khác. Vui lòng thử lại.");
        }

        await _eventPublisher.PublishAsync(
            new AddendumStatusChangedEvent(
                addendum.Id,
                addendum.ContractId,
                addendum.Code,
                previousStatus.ToString(),
                addendum.Status.ToString(),
                request.ActorUserId == Guid.Empty ? null : request.ActorUserId,
                trimmedReason,
                DateTimeOffset.UtcNow),
            ct);

        if (targetStatus == ContractStatus.Approved && _addendumApplicationService != null)
        {
            var businessToday = DateOnly.FromDateTime(_timeProvider.GetUtcNow().ToOffset(TimeSpan.FromHours(7)).DateTime);
            await _addendumApplicationService.ApplyIfEffectiveAsync(
                addendum.Id,
                businessToday,
                request.ActorUserId == Guid.Empty ? null : request.ActorUserId,
                ct);
        }
    }

    private static ContractStatus ParseOutcomeStatus(string outcome)
    {
        if (string.Equals(outcome, "Approved", StringComparison.OrdinalIgnoreCase))
            return ContractStatus.Approved;
        if (string.Equals(outcome, "Rejected", StringComparison.OrdinalIgnoreCase))
            return ContractStatus.Rejected;
        if (string.Equals(outcome, "RevisionRequested", StringComparison.OrdinalIgnoreCase))
            return ContractStatus.RevisionRequested;

        throw new ValidationAppException(
            nameof(WorkflowOutcomeSyncRequest.Outcome),
            $"Kết quả duyệt '{outcome}' không hợp lệ. Chỉ hỗ trợ: Approved, Rejected, RevisionRequested.");
    }
}
