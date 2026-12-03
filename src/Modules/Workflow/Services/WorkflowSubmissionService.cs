using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.BuildingBlocks.Workflow;
using Qtkd.Modules.Workflow.Entities;
using Qtkd.Modules.Workflow.Persistence;

namespace Qtkd.Modules.Workflow.Services;

public sealed class WorkflowSubmissionService : IWorkflowSubmissionClient
{
    private const int MaxIdempotencyKeyLength = 100;
    private const int MaxCommentLength = 1000;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly WorkflowDbContext _dbContext;
    private readonly IUserDirectoryLookup? _userDirectoryLookup;

    public WorkflowSubmissionService(
        WorkflowDbContext dbContext,
        IUserDirectoryLookup? userDirectoryLookup = null)
    {
        _dbContext = dbContext;
        _userDirectoryLookup = userDirectoryLookup;
    }

    public async Task<WorkflowSubmissionResult?> FindByIdempotencyKeyAsync(
        Guid userId,
        string idempotencyKey,
        string? entityType = null,
        Guid? entityId = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey))
        {
            return null;
        }

        var normalizedKey = NormalizeIdempotencyKey(idempotencyKey);
        var record = await _dbContext.IdempotencyRecords
            .AsNoTracking()
            .FirstOrDefaultAsync(r =>
                r.UserId == userId
                && r.IdempotencyKey == normalizedKey
                && r.ExpiresAt > DateTimeOffset.UtcNow, ct);

        if (record == null)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(entityType) && entityId.HasValue)
        {
            var expectedHash = ComputeRequestHash(WorkflowEntityTypeParser.Parse(entityType), entityId.Value);
            if (!string.Equals(record.RequestHash, expectedHash, StringComparison.Ordinal))
            {
                throw new ConflictException("Idempotency-Key đã được sử dụng cho một hồ sơ khác.");
            }
        }

        if (string.IsNullOrWhiteSpace(record.ResponseBody))
        {
            return null;
        }

        var cached = JsonSerializer.Deserialize<WorkflowSubmissionResult>(record.ResponseBody, JsonOptions);
        return cached is null ? null : cached with { IsIdempotentReplay = true };
    }

    public async Task<WorkflowSubmissionResult> SubmitAsync(
        WorkflowSubmissionRequest request,
        CancellationToken ct = default)
    {
        if (request.SubmittedByUserId == Guid.Empty)
        {
            throw new ValidationAppException(nameof(request.SubmittedByUserId), "Người gửi trình duyệt không hợp lệ.");
        }

        var normalizedComment = request.Comment?.Trim();
        if (!string.IsNullOrEmpty(normalizedComment) && normalizedComment.Length > MaxCommentLength)
        {
            throw new ValidationAppException(
                nameof(request.Comment),
                $"Ghi chú trình duyệt không được vượt quá {MaxCommentLength} ký tự.");
        }

        var entityType = WorkflowEntityTypeParser.Parse(request.EntityType);
        var requestHash = ComputeRequestHash(entityType, request.EntityId);
        var normalizedKey = NormalizeIdempotencyKey(request.IdempotencyKey);
        var now = DateTimeOffset.UtcNow;

        IdempotencyRecord? existingRecord = null;
        if (normalizedKey != null)
        {
            existingRecord = await _dbContext.IdempotencyRecords
                .FirstOrDefaultAsync(r =>
                    r.UserId == request.SubmittedByUserId
                    && r.IdempotencyKey == normalizedKey, ct);

            if (existingRecord != null && existingRecord.ExpiresAt > now)
            {
                if (!string.Equals(existingRecord.RequestHash, requestHash, StringComparison.Ordinal))
                {
                    throw new ConflictException("Idempotency-Key đã được sử dụng cho một hồ sơ khác.");
                }

                if (!string.IsNullOrWhiteSpace(existingRecord.ResponseBody))
                {
                    var replay = JsonSerializer.Deserialize<WorkflowSubmissionResult>(existingRecord.ResponseBody, JsonOptions);
                    if (replay != null)
                    {
                        return replay with { IsIdempotentReplay = true };
                    }
                }
            }
        }

        var hasRunningInstance = await _dbContext.WorkflowInstances
            .AsNoTracking()
            .AnyAsync(i => i.EntityType == entityType
                           && i.EntityId == request.EntityId
                           && i.Status == WorkflowInstanceStatus.Running, ct);

        if (hasRunningInstance)
        {
            throw new ConflictException($"Hồ sơ {entityType} '{request.EntityId}' đang có quy trình phê duyệt đang chạy.");
        }

        var definition = await _dbContext.WorkflowDefinitions
            .AsNoTracking()
            .Include(d => d.Steps)
            .Where(d => d.EntityType == entityType && d.IsActive)
            .OrderByDescending(d => d.Version)
            .FirstOrDefaultAsync(ct);

        if (definition == null || definition.Steps.Count == 0)
        {
            throw new UnprocessableEntityException(
                $"Chưa cấu hình quy trình phê duyệt đang hoạt động cho '{entityType}'.",
                [$"Không tìm thấy WorkflowDefinition active cho {entityType}."]);
        }

        var orderedSteps = definition.Steps.OrderBy(s => s.StepOrder).ToList();
        var pendingCountsCache = await LoadPendingCountsAsync(ct);

        var directAssigneeIds = orderedSteps
            .Where(s => s.AssigneeType == AssigneeType.User && s.AssigneeUserId.HasValue && s.AssigneeUserId.Value != Guid.Empty)
            .Select(s => s.AssigneeUserId!.Value)
            .Distinct()
            .ToList();

        var directUsersById = directAssigneeIds.Count > 0 && _userDirectoryLookup != null
            ? await _userDirectoryLookup.GetUsersByIdsAsync(directAssigneeIds, ct)
            : new Dictionary<Guid, DirectoryUserSummary>();

        var instanceId = Guid.CreateVersion7();
        var stepInstances = new List<WorkflowStepInstance>(orderedSteps.Count);

        for (var index = 0; index < orderedSteps.Count; index++)
        {
            var stepDef = orderedSteps[index];
            var assigneeUserId = await ResolveAssigneeUserIdAsync(stepDef, pendingCountsCache, directUsersById, ct);
            var isFirstStep = index == 0;

            if (isFirstStep)
            {
                pendingCountsCache[assigneeUserId] = pendingCountsCache.GetValueOrDefault(assigneeUserId) + 1;
            }

            stepInstances.Add(new WorkflowStepInstance
            {
                Id = Guid.CreateVersion7(),
                InstanceId = instanceId,
                StepDefinitionId = stepDef.Id,
                StepOrder = stepDef.StepOrder,
                AssigneeUserId = assigneeUserId,
                Status = isFirstStep ? WorkflowStepStatus.Pending : WorkflowStepStatus.Waiting,
                CreatedAt = now
            });
        }

        var firstStep = stepInstances[0];
        var instance = new WorkflowInstance
        {
            Id = instanceId,
            DefinitionId = definition.Id,
            EntityType = entityType,
            EntityId = request.EntityId,
            Status = WorkflowInstanceStatus.Running,
            CurrentStepOrder = firstStep.StepOrder,
            StartedByUserId = request.SubmittedByUserId,
            StartedAt = now,
            CreatedAt = now,
            Steps = stepInstances,
            History =
            {
                new WorkflowHistory
                {
                    Id = Guid.CreateVersion7(),
                    InstanceId = instanceId,
                    StepInstanceId = firstStep.Id,
                    Action = WorkflowAction.Submit,
                    ActorUserId = request.SubmittedByUserId,
                    FromStatus = "Draft",
                    ToStatus = WorkflowInstanceStatus.Running.ToString(),
                    Comment = normalizedComment,
                    OccurredAt = now
                }
            }
        };

        _dbContext.WorkflowInstances.Add(instance);

        var result = new WorkflowSubmissionResult(
            instance.Id,
            firstStep.StepOrder,
            firstStep.AssigneeUserId,
            instance.Status.ToString(),
            IsIdempotentReplay: false);

        if (normalizedKey != null)
        {
            var serializedResult = JsonSerializer.Serialize(result, JsonOptions);
            if (existingRecord != null)
            {
                existingRecord.RequestHash = requestHash;
                existingRecord.ResponseStatus = 200;
                existingRecord.ResponseBody = serializedResult;
                existingRecord.ExpiresAt = now.AddHours(24);
            }
            else
            {
                _dbContext.IdempotencyRecords.Add(new IdempotencyRecord
                {
                    Id = Guid.CreateVersion7(),
                    UserId = request.SubmittedByUserId,
                    IdempotencyKey = normalizedKey,
                    RequestHash = requestHash,
                    ResponseStatus = 200,
                    ResponseBody = serializedResult,
                    ExpiresAt = now.AddHours(24)
                });
            }
        }

        try
        {
            await _dbContext.SaveChangesAsync(ct);
            return result;
        }
        catch (DbUpdateException ex)
        {
            _dbContext.ChangeTracker.Clear();

            if (normalizedKey != null)
            {
                var concurrentReplay = await FindByIdempotencyKeyAsync(
                    request.SubmittedByUserId,
                    normalizedKey,
                    entityType.ToString(),
                    request.EntityId,
                    ct);
                if (concurrentReplay != null)
                {
                    return concurrentReplay;
                }

                if (IsUniqueConstraintViolation(ex, "uq_idempotency_records_user_id_idempotency_key"))
                {
                    throw new ConflictException("Idempotency-Key đang được sử dụng bởi một yêu cầu khác.");
                }
            }

            if (IsUniqueConstraintViolation(ex, "uq_workflow_instances_entity_running") ||
                await _dbContext.WorkflowInstances.AsNoTracking().AnyAsync(
                    i => i.EntityType == entityType && i.EntityId == request.EntityId && i.Status == WorkflowInstanceStatus.Running, ct))
            {
                throw new ConflictException($"Hồ sơ {entityType} '{request.EntityId}' đang có quy trình phê duyệt đang chạy.");
            }

            throw;
        }
    }

    public async Task RollbackSubmissionAsync(
        Guid workflowInstanceId,
        Guid? userId = null,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        var instance = await _dbContext.WorkflowInstances
            .Include(i => i.Steps)
            .Include(i => i.History)
            .FirstOrDefaultAsync(i => i.Id == workflowInstanceId, ct);

        if (instance == null || instance.Status != WorkflowInstanceStatus.Running)
        {
            return;
        }

        if (instance.Steps.Any(s => s.ActedByUserId.HasValue || s.Status is not (WorkflowStepStatus.Pending or WorkflowStepStatus.Waiting)))
        {
            return;
        }

        if (instance.History.Count > 0)
        {
            _dbContext.WorkflowHistory.RemoveRange(instance.History);
        }

        if (instance.Steps.Count > 0)
        {
            _dbContext.WorkflowStepInstances.RemoveRange(instance.Steps);
        }

        _dbContext.WorkflowInstances.Remove(instance);

        var normalizedKey = string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey.Trim();
        if (userId.HasValue && userId.Value != Guid.Empty && normalizedKey != null)
        {
            var idemRecord = await _dbContext.IdempotencyRecords
                .FirstOrDefaultAsync(r => r.UserId == userId.Value && r.IdempotencyKey == normalizedKey, ct);
            if (idemRecord != null)
            {
                _dbContext.IdempotencyRecords.Remove(idemRecord);
            }
        }

        await _dbContext.SaveChangesAsync(ct);
    }

    private async Task<Dictionary<Guid, int>> LoadPendingCountsAsync(CancellationToken ct)
    {
        return await _dbContext.WorkflowStepInstances
            .AsNoTracking()
            .Where(s => s.Status == WorkflowStepStatus.Pending)
            .GroupBy(s => s.AssigneeUserId)
            .Select(g => new { UserId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.UserId, x => x.Count, ct);
    }

    private async Task<Guid> ResolveAssigneeUserIdAsync(
        WorkflowStepDefinition stepDef,
        Dictionary<Guid, int> pendingCounts,
        IReadOnlyDictionary<Guid, DirectoryUserSummary> directUsersById,
        CancellationToken ct)
    {
        if (stepDef.AssigneeType == AssigneeType.User)
        {
            if (!stepDef.AssigneeUserId.HasValue || stepDef.AssigneeUserId.Value == Guid.Empty)
            {
                throw new UnprocessableEntityException(
                    $"Bước duyệt '{stepDef.Name}' chưa chỉ định người duyệt cụ thể.",
                    [$"AssigneeUserId của bước {stepDef.StepOrder} đang trống."]);
            }

            if (_userDirectoryLookup != null
                && (!directUsersById.TryGetValue(stepDef.AssigneeUserId.Value, out var directUser) || !directUser.IsActive))
            {
                throw new UnprocessableEntityException(
                    $"Người duyệt được chỉ định cho bước '{stepDef.Name}' không tồn tại hoặc đang bị vô hiệu hóa.",
                    [$"AssigneeUserId={stepDef.AssigneeUserId.Value} không hợp lệ hoặc không còn hoạt động."]);
            }

            return stepDef.AssigneeUserId.Value;
        }

        if (!stepDef.AssigneeRoleId.HasValue || !stepDef.AssigneeDepartmentId.HasValue || _userDirectoryLookup == null)
        {
            throw new UnprocessableEntityException(
                $"Bước duyệt '{stepDef.Name}' thiếu cấu hình vai trò/phòng ban hoặc dịch vụ tra cứu nhân sự.",
                [$"Không thể phân công người duyệt cho bước {stepDef.StepOrder}."]);
        }

        var candidates = await _userDirectoryLookup.GetActiveUsersByRoleAndDepartmentAsync(
            stepDef.AssigneeRoleId.Value,
            stepDef.AssigneeDepartmentId.Value,
            ct);

        if (candidates.Count == 0)
        {
            throw new UnprocessableEntityException(
                $"Bước duyệt '{stepDef.Name}' không có nhân sự phù hợp đang hoạt động để phân công.",
                [$"Không tìm thấy người dùng active thuộc Role={stepDef.AssigneeRoleId} và Department={stepDef.AssigneeDepartmentId}."]);
        }

        // Điểm 3 Sprint 2: Least Loaded (ít bước Pending nhất), tie-break theo Username ASC.
        var chosen = candidates
            .OrderBy(u => pendingCounts.GetValueOrDefault(u.Id, 0))
            .ThenBy(u => u.Username, StringComparer.OrdinalIgnoreCase)
            .First();

        return chosen.Id;
    }

    private static string? NormalizeIdempotencyKey(string? idempotencyKey)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey))
        {
            return null;
        }

        var trimmed = idempotencyKey.Trim();
        if (trimmed.Length > MaxIdempotencyKeyLength)
        {
            throw new ValidationAppException(
                "Idempotency-Key",
                $"Idempotency-Key không được vượt quá {MaxIdempotencyKeyLength} ký tự.");
        }

        return trimmed;
    }

    private static bool IsUniqueConstraintViolation(DbUpdateException ex, string constraintName)
    {
        var inner = ex.InnerException;
        while (inner != null)
        {
            if (inner.Message.Contains(constraintName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            inner = inner.InnerException;
        }

        return ex.Message.Contains(constraintName, StringComparison.OrdinalIgnoreCase);
    }

    private static string ComputeRequestHash(WorkflowEntityType entityType, Guid entityId)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{entityType}:{entityId:D}"));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
