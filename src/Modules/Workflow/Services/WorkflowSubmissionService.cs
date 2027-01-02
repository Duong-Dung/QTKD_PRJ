using System.Security.Cryptography;
using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.BuildingBlocks.Outbox;
using Qtkd.BuildingBlocks.Workflow;
using Qtkd.Modules.Workflow.Entities;
using Qtkd.Modules.Workflow.Persistence;

namespace Qtkd.Modules.Workflow.Services;

/// <summary>
/// TASK-46: creates a version-bound Workflow run through the module adapter.
/// PostgreSQL transaction locks serialize retries; TASK-67 owns assignee selection.
/// Business validation and document state transitions remain in the calling module.
/// </summary>
public sealed class WorkflowSubmissionService : IWorkflowSubmissionClient
{
    private const int MaxIdempotencyKeyLength = 100;
    private const int MaxCommentLength = 1000;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly WorkflowDbContext _dbContext;
    private readonly IUserDirectoryLookup? _userDirectoryLookup;
    private readonly IWorkflowAssigneeResolver _assigneeResolver;
    private readonly IOutboxPublisher? _outboxPublisher;

    public WorkflowSubmissionService(
        WorkflowDbContext dbContext,
        IUserDirectoryLookup? userDirectoryLookup = null,
        IWorkflowAssigneeResolver? assigneeResolver = null,
        IOutboxPublisher? outboxPublisher = null)
    {
        _dbContext = dbContext;
        _userDirectoryLookup = userDirectoryLookup;
        _assigneeResolver = assigneeResolver ?? new WorkflowAssigneeResolver(dbContext, userDirectoryLookup);
        _outboxPublisher = outboxPublisher;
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
        if (request.EntityId == Guid.Empty)
        {
            throw new ValidationAppException(nameof(request.EntityId), "Mã hồ sơ trình duyệt không hợp lệ.");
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
        // Serialize keyed retries before checking the cache, then serialize all submissions
        // for the same document. Locks are scoped to this transaction, not to the process.
        await using var transaction = _dbContext.Database.ProviderName == "Npgsql.EntityFrameworkCore.PostgreSQL"
            && _dbContext.Database.CurrentTransaction == null
            ? await _dbContext.Database.BeginTransactionAsync(ct) : null;
        if (_dbContext.Database.CurrentTransaction != null)
        {
            if (normalizedKey != null)
                await LockSubmissionAsync($"key:{request.SubmittedByUserId:D}:{normalizedKey}", ct);
            await LockSubmissionAsync($"entity:{entityType}:{request.EntityId:D}", ct);
        }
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
        if (!orderedSteps.Select(s => s.StepOrder).SequenceEqual(Enumerable.Range(1, orderedSteps.Count)))
        {
            throw new UnprocessableEntityException("Cấu hình quy trình có thứ tự bước không hợp lệ.",
                ["Các bước duyệt phải liên tiếp từ 1; hãy sửa cấu hình trước khi gửi duyệt."]);
        }
        var pendingCountsCache = await _assigneeResolver.LoadPendingCountsAsync(ct);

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
            var assigneeUserId = await _assigneeResolver.ResolveAssigneeUserIdAsync(
                stepDef,
                pendingCountsCache,
                directUsersById,
                ct);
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
            if (transaction != null) await transaction.CommitAsync(ct);

            if (_outboxPublisher is not null)
            {
                var firstStepDef = orderedSteps[0];
                await _outboxPublisher.EnqueueAsync(
                    OutboxEventTypes.WorkflowStepAssigned,
                    new
                    {
                        workflowInstanceId = instance.Id,
                        stepInstanceId = firstStep.Id,
                        stepOrder = firstStep.StepOrder,
                        stepName = firstStepDef.Name,
                        entityType = entityType.ToString(),
                        entityId = request.EntityId,
                        assigneeUserId = firstStep.AssigneeUserId,
                        startedByUserId = request.SubmittedByUserId,
                        actorUserId = request.SubmittedByUserId,
                        isSubmission = true,
                        comment = normalizedComment,
                        occurredAt = now
                    },
                    aggregateId: request.EntityId,
                    idempotencyKey: $"workflow-step-assigned:{instance.Id:N}:{firstStep.Id:N}",
                    ct: ct);
            }

            return result;
        }
        catch (DbUpdateException ex)
        {
            // A caller-owned transaction (e.g. PriceList submission) rolls back all participating modules.
            if (transaction == null && _dbContext.Database.CurrentTransaction != null) throw;
            // A failed PostgreSQL transaction cannot be queried until it has rolled back.
            if (transaction != null) await transaction.RollbackAsync(CancellationToken.None);
            _dbContext.ChangeTracker.Clear();

            if (normalizedKey != null && (IsUniqueConstraintViolation(ex, "uq_idempotency_records_user_id_idempotency_key")
                || IsUniqueConstraintViolation(ex, "uq_workflow_instances_entity_running")))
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

            if (IsUniqueConstraintViolation(ex, "uq_workflow_instances_entity_running"))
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
        return ex.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation
        } postgres && postgres.ConstraintName == constraintName;
    }

    private Task<int> LockSubmissionAsync(string resource, CancellationToken ct)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("workflow-submit:" + resource));
        var lockId = BinaryPrimitives.ReadInt64BigEndian(hash);
        return _dbContext.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({lockId})", ct);
    }

    private static string ComputeRequestHash(WorkflowEntityType entityType, Guid entityId)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{entityType}:{entityId:D}"));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
