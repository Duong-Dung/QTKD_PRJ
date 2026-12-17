using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Contracts;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Workflow.Entities;
using Qtkd.Modules.Workflow.Persistence;

namespace Qtkd.Modules.Workflow.Services;

public sealed class ModuleWorkflowService : IModuleWorkflowService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly WorkflowDbContext _dbContext;
    private readonly IUserDirectoryLookup _userLookup;
    private readonly IEnumerable<IWorkflowEntityStatusSyncHandler> _syncHandlers;

    public ModuleWorkflowService(
        WorkflowDbContext dbContext,
        IUserDirectoryLookup userLookup,
        IEnumerable<IWorkflowEntityStatusSyncHandler> syncHandlers)
    {
        _dbContext = dbContext;
        _userLookup = userLookup;
        _syncHandlers = syncHandlers;
    }

    public async Task<WorkflowSubmissionResult> SubmitAsync(WorkflowSubmissionRequest request, CancellationToken ct = default)
    {
        var entityType = ParseEntityType(request.EntityType);
        var actorId = await _userLookup.ResolveValidActorOrDefaultAsync(request.SubmittedByUserId, ct)
            ?? throw new ConflictException("Không tìm thấy người dùng hợp lệ để khởi tạo quy trình duyệt.");

        var normalizedKey = string.IsNullOrWhiteSpace(request.IdempotencyKey) ? null : request.IdempotencyKey.Trim();
        var requestHash = ComputeRequestHash(entityType, request.EntityId);
        var now = DateTimeOffset.UtcNow;

        if (normalizedKey is not null)
        {
            var existingRecord = await _dbContext.IdempotencyRecords
                .FirstOrDefaultAsync(r => r.UserId == actorId && r.IdempotencyKey == normalizedKey, ct);

            if (existingRecord is not null && existingRecord.ExpiresAt > now)
            {
                if (!string.Equals(existingRecord.RequestHash, requestHash, StringComparison.Ordinal))
                {
                    throw new ConflictException("Idempotency-Key đã được sử dụng cho một hồ sơ khác.");
                }

                if (!string.IsNullOrWhiteSpace(existingRecord.ResponseBody))
                {
                    var replay = JsonSerializer.Deserialize<WorkflowSubmissionResult>(existingRecord.ResponseBody, JsonOptions);
                    if (replay is not null)
                    {
                        return replay with { IsIdempotentReplay = true };
                    }
                }
            }
        }

        var hasRunning = await _dbContext.WorkflowInstances
            .AsNoTracking()
            .AnyAsync(i => i.EntityType == entityType && i.EntityId == request.EntityId && i.Status == WorkflowInstanceStatus.Running, ct);

        if (hasRunning)
        {
            throw new ConflictException("Hồ sơ này đang có quy trình phê duyệt đang chạy.");
        }

        var definition = await _dbContext.WorkflowDefinitions
            .Include(d => d.Steps)
            .Where(d => d.EntityType == entityType && d.IsActive)
            .OrderByDescending(d => d.Version)
            .FirstOrDefaultAsync(ct);

        if (definition is null || definition.Steps.Count == 0)
        {
            throw new NotFoundException($"Chưa cấu hình quy trình duyệt đang hoạt động cho '{entityType}'.");
        }

        var orderedSteps = definition.Steps.OrderBy(s => s.StepOrder).ToList();
        var stepAssignees = new Dictionary<Guid, Guid>(orderedSteps.Count);

        foreach (var step in orderedSteps)
        {
            var assigneeId = await ResolveStepAssigneeAsync(step, actorId, ct);
            stepAssignees[step.Id] = assigneeId;
        }

        var firstStepDef = orderedSteps[0];
        var instance = new WorkflowInstance
        {
            Id = Guid.CreateVersion7(),
            DefinitionId = definition.Id,
            EntityType = entityType,
            EntityId = request.EntityId,
            Status = WorkflowInstanceStatus.Running,
            CurrentStepOrder = firstStepDef.StepOrder,
            StartedByUserId = actorId,
            StartedAt = now,
            CreatedAt = now
        };

        var stepInstances = orderedSteps.Select((stepDef, index) => new WorkflowStepInstance
        {
            Id = Guid.CreateVersion7(),
            InstanceId = instance.Id,
            StepDefinitionId = stepDef.Id,
            StepOrder = stepDef.StepOrder,
            AssigneeUserId = stepAssignees[stepDef.Id],
            Status = index == 0 ? WorkflowStepStatus.Pending : WorkflowStepStatus.Waiting,
            CreatedAt = now
        }).ToList();

        var firstStepInstance = stepInstances[0];
        var submitHistory = new WorkflowHistory
        {
            Id = Guid.CreateVersion7(),
            InstanceId = instance.Id,
            StepInstanceId = firstStepInstance.Id,
            Action = WorkflowAction.Submit,
            ActorUserId = actorId,
            FromStatus = "Reconciled",
            ToStatus = "Submitted",
            Comment = string.IsNullOrWhiteSpace(request.Comment) ? "Gửi phê duyệt bảng thanh toán" : request.Comment.Trim(),
            OccurredAt = now
        };

        _dbContext.WorkflowInstances.Add(instance);
        _dbContext.WorkflowStepInstances.AddRange(stepInstances);
        _dbContext.WorkflowHistory.Add(submitHistory);

        var result = new WorkflowSubmissionResult(
            instance.Id,
            firstStepInstance.StepOrder,
            firstStepInstance.AssigneeUserId,
            instance.Status.ToString());

        if (normalizedKey is not null)
        {
            _dbContext.IdempotencyRecords.Add(new IdempotencyRecord
            {
                Id = Guid.CreateVersion7(),
                UserId = actorId,
                IdempotencyKey = normalizedKey,
                RequestHash = requestHash,
                ResponseStatus = 200,
                ResponseBody = JsonSerializer.Serialize(result, JsonOptions),
                ExpiresAt = now.AddHours(24)
            });
        }

        await _dbContext.SaveChangesAsync(ct);
        return result;
    }

    public async Task<WorkflowTimelineDto?> GetTimelineAsync(string entityType, Guid entityId, CancellationToken ct = default)
    {
        var parsedType = ParseEntityType(entityType);
        var instance = await _dbContext.WorkflowInstances
            .AsNoTracking()
            .Include(i => i.Steps)
                .ThenInclude(s => s.StepDefinition)
            .Include(i => i.History)
            .Where(i => i.EntityType == parsedType && i.EntityId == entityId)
            .OrderByDescending(i => i.StartedAt)
            .FirstOrDefaultAsync(ct);

        if (instance is null)
        {
            return null;
        }

        return await MapTimelineAsync(instance, ct);
    }

    public async Task<WorkflowTimelineDto> ApproveAsync(Guid instanceId, Guid actorUserId, string? comment, CancellationToken ct = default)
    {
        var instance = await _dbContext.WorkflowInstances
            .Include(i => i.Steps)
                .ThenInclude(s => s.StepDefinition)
            .Include(i => i.History)
            .FirstOrDefaultAsync(i => i.Id == instanceId, ct);

        if (instance is null)
        {
            throw new NotFoundException("Quy trình phê duyệt", instanceId);
        }

        if (instance.Status != WorkflowInstanceStatus.Running)
        {
            throw new ConflictException($"Quy trình đang ở trạng thái '{instance.Status}', không thể phê duyệt.");
        }

        var currentStep = instance.Steps
            .OrderBy(s => s.StepOrder)
            .FirstOrDefault(s => s.Status == WorkflowStepStatus.Pending)
            ?? throw new ConflictException("Không có bước nào đang chờ duyệt.");

        var validActorId = await _userLookup.ResolveValidActorOrDefaultAsync(actorUserId, ct) ?? currentStep.AssigneeUserId;
        var now = DateTimeOffset.UtcNow;

        currentStep.Status = WorkflowStepStatus.Approved;
        currentStep.ActedByUserId = validActorId;
        currentStep.ActedAt = now;
        currentStep.Comment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();
        currentStep.UpdatedAt = now;

        _dbContext.WorkflowHistory.Add(new WorkflowHistory
        {
            Id = Guid.CreateVersion7(),
            InstanceId = instance.Id,
            StepInstanceId = currentStep.Id,
            Action = WorkflowAction.Approve,
            ActorUserId = validActorId,
            FromStatus = "Pending",
            ToStatus = "Approved",
            Comment = currentStep.Comment,
            OccurredAt = now
        });

        var nextStep = instance.Steps
            .Where(s => s.StepOrder > currentStep.StepOrder && s.Status == WorkflowStepStatus.Waiting)
            .OrderBy(s => s.StepOrder)
            .FirstOrDefault();

        if (nextStep is not null)
        {
            nextStep.Status = WorkflowStepStatus.Pending;
            nextStep.UpdatedAt = now;
            instance.CurrentStepOrder = nextStep.StepOrder;
        }
        else
        {
            instance.Status = WorkflowInstanceStatus.Approved;
            instance.CompletedAt = now;
            await SyncEntityStatusAsync(instance.EntityType.ToString(), instance.EntityId, "Approved", validActorId, comment, ct);
        }

        instance.UpdatedAt = now;
        await _dbContext.SaveChangesAsync(ct);

        return await MapTimelineAsync(instance, ct);
    }

    public async Task<WorkflowTimelineDto> RejectAsync(Guid instanceId, Guid actorUserId, string reason, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ValidationAppException(nameof(reason), "Vui lòng nhập lý do từ chối.");
        }

        var instance = await _dbContext.WorkflowInstances
            .Include(i => i.Steps)
                .ThenInclude(s => s.StepDefinition)
            .Include(i => i.History)
            .FirstOrDefaultAsync(i => i.Id == instanceId, ct);

        if (instance is null)
        {
            throw new NotFoundException("Quy trình phê duyệt", instanceId);
        }

        if (instance.Status != WorkflowInstanceStatus.Running)
        {
            throw new ConflictException($"Quy trình đang ở trạng thái '{instance.Status}', không thể từ chối.");
        }

        var currentStep = instance.Steps
            .OrderBy(s => s.StepOrder)
            .FirstOrDefault(s => s.Status == WorkflowStepStatus.Pending)
            ?? throw new ConflictException("Không có bước nào đang chờ duyệt.");

        var validActorId = await _userLookup.ResolveValidActorOrDefaultAsync(actorUserId, ct) ?? currentStep.AssigneeUserId;
        var now = DateTimeOffset.UtcNow;
        var trimmedReason = reason.Trim();

        currentStep.Status = WorkflowStepStatus.Rejected;
        currentStep.ActedByUserId = validActorId;
        currentStep.ActedAt = now;
        currentStep.Comment = trimmedReason;
        currentStep.UpdatedAt = now;

        instance.Status = WorkflowInstanceStatus.Rejected;
        instance.CompletedAt = now;
        instance.UpdatedAt = now;

        _dbContext.WorkflowHistory.Add(new WorkflowHistory
        {
            Id = Guid.CreateVersion7(),
            InstanceId = instance.Id,
            StepInstanceId = currentStep.Id,
            Action = WorkflowAction.Reject,
            ActorUserId = validActorId,
            FromStatus = "Pending",
            ToStatus = "Rejected",
            Comment = trimmedReason,
            OccurredAt = now
        });

        await SyncEntityStatusAsync(instance.EntityType.ToString(), instance.EntityId, "Rejected", validActorId, trimmedReason, ct);
        await _dbContext.SaveChangesAsync(ct);

        return await MapTimelineAsync(instance, ct);
    }

    private async Task SyncEntityStatusAsync(
        string entityType,
        Guid entityId,
        string outcome,
        Guid actorUserId,
        string? reason,
        CancellationToken ct)
    {
        foreach (var handler in _syncHandlers)
        {
            if (string.Equals(handler.EntityType, entityType, StringComparison.OrdinalIgnoreCase))
            {
                await handler.SyncOutcomeAsync(entityId, outcome, actorUserId, reason, ct);
            }
        }
    }

    private async Task<Guid> ResolveStepAssigneeAsync(WorkflowStepDefinition step, Guid fallbackUserId, CancellationToken ct)
    {
        if (step.AssigneeType == AssigneeType.User && step.AssigneeUserId.HasValue)
        {
            return step.AssigneeUserId.Value;
        }

        if (step.AssigneeRoleId.HasValue && step.AssigneeDepartmentId.HasValue)
        {
            var candidates = await _userLookup.GetActiveUsersByRoleAndDepartmentAsync(
                step.AssigneeRoleId.Value,
                step.AssigneeDepartmentId.Value,
                ct);

            if (candidates.Count > 0)
            {
                var candidateIds = candidates.Select(c => c.Id).ToList();
                var openLoads = await _dbContext.WorkflowStepInstances
                    .AsNoTracking()
                    .Where(s => s.Status == WorkflowStepStatus.Pending && candidateIds.Contains(s.AssigneeUserId))
                    .GroupBy(s => s.AssigneeUserId)
                    .Select(g => new { UserId = g.Key, Count = g.Count() })
                    .ToDictionaryAsync(x => x.UserId, x => x.Count, ct);

                return candidates
                    .OrderBy(c => openLoads.GetValueOrDefault(c.Id, 0))
                    .ThenBy(c => c.Id)
                    .First()
                    .Id;
            }
        }

        return fallbackUserId;
    }

    private async Task<WorkflowTimelineDto> MapTimelineAsync(WorkflowInstance instance, CancellationToken ct)
    {
        var userIds = instance.Steps
            .SelectMany(s => new[] { s.AssigneeUserId, s.ActedByUserId ?? Guid.Empty })
            .Concat(instance.History.Select(h => h.ActorUserId))
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToList();

        var users = await _userLookup.GetUsersByIdsAsync(userIds, ct);

        var steps = instance.Steps
            .OrderBy(s => s.StepOrder)
            .Select(s => new WorkflowStepTimelineDto(
                s.Id,
                s.StepOrder,
                s.StepDefinition?.Name ?? $"Bước {s.StepOrder}",
                s.Status.ToString(),
                s.AssigneeUserId,
                users.TryGetValue(s.AssigneeUserId, out var assignee) ? assignee.FullName : "Người duyệt",
                s.ActedByUserId,
                s.ActedByUserId.HasValue && users.TryGetValue(s.ActedByUserId.Value, out var actedBy) ? actedBy.FullName : null,
                s.ActedAt,
                s.Comment))
            .ToList();

        var history = instance.History
            .OrderByDescending(h => h.OccurredAt)
            .Select(h => new WorkflowHistoryItemDto(
                h.Id,
                h.Action.ToString(),
                h.ActorUserId,
                users.TryGetValue(h.ActorUserId, out var actor) ? actor.FullName : "Hệ thống",
                h.FromStatus,
                h.ToStatus,
                h.Comment,
                h.OccurredAt))
            .ToList();

        return new WorkflowTimelineDto(
            instance.Id,
            instance.EntityType.ToString(),
            instance.EntityId,
            instance.Status.ToString(),
            instance.CurrentStepOrder,
            instance.StartedAt,
            instance.CompletedAt,
            steps,
            history);
    }

    private static WorkflowEntityType ParseEntityType(string raw)
    {
        var normalized = (raw ?? string.Empty).Trim().Replace("-", string.Empty).Replace("_", string.Empty).ToLowerInvariant();
        return normalized switch
        {
            "contract" or "contracts" => WorkflowEntityType.Contract,
            "addendum" or "addenda" => WorkflowEntityType.Addendum,
            "pricelist" or "pricelists" or "pricing" => WorkflowEntityType.PriceList,
            "paymentstatement" or "paymentstatements" or "payment" or "payments" => WorkflowEntityType.PaymentStatement,
            _ => throw new ValidationAppException("entityType", $"Loại hồ sơ '{raw}' không hợp lệ.")
        };
    }

    private static string ComputeRequestHash(WorkflowEntityType entityType, Guid entityId)
    {
        var payload = $"{entityType}:{entityId:D}";
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
