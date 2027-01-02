using Microsoft.EntityFrameworkCore;
using Npgsql;
using Qtkd.BuildingBlocks.Contracts;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.BuildingBlocks.Outbox;
using Qtkd.BuildingBlocks.Workflow;
using Qtkd.Modules.Workflow.DTOs;
using Qtkd.Modules.Workflow.Entities;
using Qtkd.Modules.Workflow.Persistence;

namespace Qtkd.Modules.Workflow.Services;

public sealed class WorkflowDecisionService(WorkflowDbContext db, IUserDirectoryLookup users,
    IWorkflowAssigneeResolver resolver, IContractStatusSyncService outcomes, IWorkflowDecisionUnitOfWork unitOfWork,
    IEnumerable<IWorkflowSubject>? subjects = null,
    IEnumerable<IWorkflowEntityStatusSyncHandler>? entitySyncHandlers = null,
    IOutboxPublisher? outboxPublisher = null)
{
    public async Task<WorkflowDecisionResultDto> DecideAsync(Guid instanceId, Guid actorId,
        WorkflowAction action, WorkflowDecisionRequest request, CancellationToken ct = default)
    {
        if (actorId == Guid.Empty) throw new UnauthorizedException();
        if (instanceId == Guid.Empty || request.StepInstanceId is null || request.StepInstanceId == Guid.Empty)
            throw new ValidationAppException("stepInstanceId", "Phải chỉ định đúng ID workflow và bước cần xử lý.");
        if (action is not (WorkflowAction.Approve or WorkflowAction.Reject or WorkflowAction.RequestRevision))
            throw new ValidationAppException("action", "Hành động duyệt không hợp lệ.");
        var comment = request.Comment?.Trim();
        if (comment?.Length > 1000) throw new ValidationAppException("comment", "Ý kiến không được vượt quá 1000 ký tự.");
        if (action != WorkflowAction.Approve && string.IsNullOrWhiteSpace(comment))
            throw new ValidationAppException("comment", "Bắt buộc nhập lý do khi từ chối hoặc yêu cầu chỉnh sửa.");
        var actors = await users.GetUsersByIdsAsync([actorId], ct);
        if (!actors.TryGetValue(actorId, out var actor) || !actor.IsActive)
            throw new ForbiddenException("Tài khoản không tồn tại hoặc đã bị khóa.");

        try
        {
            var execution = await unitOfWork.ExecuteAsync(async token =>
            {
                await LockWorkflowForDecisionAsync(instanceId, token);

                var instance = await db.WorkflowInstances.AsSplitQuery().Include(x => x.Definition!).ThenInclude(x => x.Steps)
                    .Include(x => x.Steps).SingleOrDefaultAsync(x => x.Id == instanceId, token)
                    ?? throw new NotFoundException("quy trình duyệt", instanceId);
                var current = instance.Steps.SingleOrDefault(x => x.Id == request.StepInstanceId)
                    ?? throw new NotFoundException("bước duyệt trong quy trình", request.StepInstanceId);
                // No role/admin bypass: the authenticated actor must be the concrete assignee.
                if (current.AssigneeUserId != actorId) throw new ForbiddenException("Bạn không phải người được giao xử lý bước duyệt này (APR-01).");
                if (instance.Status != WorkflowInstanceStatus.Running || current.Status != WorkflowStepStatus.Pending
                    || current.StepOrder != instance.CurrentStepOrder || current.ActedByUserId.HasValue || current.ActedAt.HasValue)
                    throw new ConflictException("Bước không còn chờ bạn xử lý, đã được xử lý hoặc chưa đến lượt (APR-02). Hãy tải lại hồ sơ.");
                if (request.ExpectedRowVersion.HasValue && current.RowVersion != request.ExpectedRowVersion.Value)
                    throw new ConflictException("Dữ liệu bước duyệt đã thay đổi bởi yêu cầu khác (xung đột phiên bản RowVersion/xmin). Hãy tải lại hồ sơ trước khi thao tác.");
                var matchingHandlers = entitySyncHandlers?
                    .Where(h => string.Equals(h.EntityType, instance.EntityType.ToString(), StringComparison.OrdinalIgnoreCase))
                    .ToList() ?? [];
                var subject = subjects?.SingleOrDefault(x => string.Equals(x.EntityType, instance.EntityType.ToString(), StringComparison.OrdinalIgnoreCase));
                if (subject == null && matchingHandlers.Count == 0 && instance.EntityType is not (WorkflowEntityType.Contract or WorkflowEntityType.Addendum))
                    throw new UnprocessableEntityException("Chưa có adapter đồng bộ kết quả duyệt cho loại hồ sơ này.");

                var definitions = instance.Definition?.Steps.OrderBy(x => x.StepOrder).ToList() ?? [];
                var steps = instance.Steps.OrderBy(x => x.StepOrder).ToList();
                if (definitions.Count == 0 || steps.Count != definitions.Count
                    || !definitions.Select(x => x.StepOrder).SequenceEqual(Enumerable.Range(1, definitions.Count))
                    || steps.Where((step, index) => step.StepOrder != definitions[index].StepOrder || step.StepDefinitionId != definitions[index].Id).Any()
                    || steps.Any(x => x.StepOrder < current.StepOrder && x.Status != WorkflowStepStatus.Approved)
                    || steps.Any(x => x.StepOrder > current.StepOrder && (x.Status != WorkflowStepStatus.Waiting || x.ActedAt.HasValue || x.ActedByUserId.HasValue)))
                    throw new ConflictException("Cấu trúc/trạng thái bước không nhất quán với phiên bản quy trình; không thể duyệt nhảy bước.");

                var currentStepDef = definitions.Single(x => x.Id == current.StepDefinitionId);
                var next = action == WorkflowAction.Approve ? steps.FirstOrDefault(x => x.StepOrder > current.StepOrder) : null;
                WorkflowStepDefinition? nextStepDef = null;
                Guid? nextAssignee = null;
                if (next != null)
                {
                    // Re-resolve with TASK-67 at activation, using the frozen definition version.
                    nextStepDef = definitions.Single(x => x.Id == next.StepDefinitionId);
                    var pendingCounts = await resolver.LoadPendingCountsAsync(token);
                    pendingCounts[actorId] = Math.Max(0, pendingCounts.GetValueOrDefault(actorId) - 1);
                    nextAssignee = await resolver.ResolveAssigneeUserIdAsync(nextStepDef, pendingCounts, ct: token);
                }
                var now = DateTimeOffset.UtcNow;
                var previous = current.Status;
                current.Status = action switch
                {
                    WorkflowAction.Approve => WorkflowStepStatus.Approved,
                    WorkflowAction.Reject => WorkflowStepStatus.Rejected,
                    _ => WorkflowStepStatus.RevisionRequested
                };
                current.ActedByUserId = actorId; current.ActedAt = now; current.Comment = comment; current.UpdatedBy = actorId; current.UpdatedAt = now;
                instance.UpdatedBy = actorId; instance.UpdatedAt = now; // Touch xmin even before changing CurrentStepOrder.
                var cancelled = new List<Guid>();
                if (action != WorkflowAction.Approve)
                {
                    instance.Status = action == WorkflowAction.Reject ? WorkflowInstanceStatus.Rejected : WorkflowInstanceStatus.RevisionRequested;
                    foreach (var remaining in steps.Where(x => x.StepOrder > current.StepOrder))
                    {
                        var oldStatus = remaining.Status;
                        remaining.Status = WorkflowStepStatus.Cancelled; remaining.UpdatedBy = actorId; remaining.UpdatedAt = now;
                        cancelled.Add(remaining.Id);
                        db.WorkflowHistory.Add(History(instance, remaining, WorkflowAction.Cancel, actorId, oldStatus, comment, now));
                    }
                }
                else if (next == null) instance.Status = WorkflowInstanceStatus.Approved;
                if (instance.Status != WorkflowInstanceStatus.Running) instance.CompletedAt = now;
                var history = History(instance, current, action, actorId, previous, comment, now);
                db.WorkflowHistory.Add(history);

                // Retire Pending first. The partial unique Pending index is immediate, so
                // activating the next row in the same unordered EF batch would be unsafe.
                await db.SaveChangesAsync(token);
                if (next != null)
                {
                    next.AssigneeUserId = nextAssignee!.Value; next.Status = WorkflowStepStatus.Pending; next.UpdatedBy = actorId; next.UpdatedAt = now;
                    instance.CurrentStepOrder = next.StepOrder; instance.UpdatedAt = DateTimeOffset.UtcNow;
                    await db.SaveChangesAsync(token);
                }
                if (instance.Status != WorkflowInstanceStatus.Running)
                {
                    var outcome = new WorkflowOutcomeSyncRequest(instance.EntityType.ToString(), instance.EntityId, instance.Status.ToString(), actorId, comment);
                    if (matchingHandlers.Count > 0)
                    {
                        foreach (var handler in matchingHandlers)
                        {
                            await handler.SyncOutcomeAsync(instance.EntityId, instance.Status.ToString(), actorId, comment, token);
                        }
                    }
                    else if (subject != null)
                    {
                        await subject.ApplyOutcomeAsync(outcome, token);
                    }
                    else
                    {
                        await outcomes.SyncStatusAsync(outcome, token);
                    }
                }

                var resultDto = new WorkflowDecisionResultDto(instance.Id, current.Id, history.Id, action.ToString(), current.Status.ToString(), instance.Status.ToString(),
                    next?.StepOrder, next?.Id, nextAssignee, now, instance.CompletedAt, cancelled);

                return new DecisionEventEnvelope(
                    resultDto,
                    instance.EntityType.ToString(),
                    instance.EntityId,
                    instance.StartedByUserId,
                    current.StepOrder,
                    currentStepDef.Name,
                    nextStepDef?.Name);
            }, ct);

            await PublishDecisionOutboxEventAsync(execution, actorId, comment, ct);
            return execution.Result;
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("Bước duyệt đã được xử lý hoặc dữ liệu đã thay đổi bởi yêu cầu khác (xung đột phiên bản). Vui lòng tải lại hồ sơ trước khi thao tác.");
        }
        catch (PostgresException ex) when (IsConcurrencyPostgresError(ex))
        {
            throw CreateConcurrencyConflictException(ex);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException pgEx && IsConcurrencyPostgresError(pgEx))
        {
            throw CreateConcurrencyConflictException(pgEx);
        }
    }

    /// <summary>
    /// TASK-101: Khóa hàng mức transaction trên PostgreSQL theo thứ tự cố định
    /// (<c>workflow_instances</c> -> <c>workflow_step_instances</c> theo <c>step_order</c>)
    /// với <c>FOR UPDATE NOWAIT</c> kết hợp optimistic concurrency (<c>xmin</c>/<c>RowVersion</c>)
    /// để chặn race condition duyệt đồng thời mà không gây deadlock.
    /// </summary>
    private async Task LockWorkflowForDecisionAsync(Guid instanceId, CancellationToken token)
    {
        if (!string.Equals(db.Database.ProviderName, "Npgsql.EntityFrameworkCore.PostgreSQL", StringComparison.Ordinal)
            || db.Database.CurrentTransaction is null)
        {
            return;
        }

        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT 1 FROM public.workflow_instances WHERE id = {instanceId} FOR UPDATE NOWAIT",
            token);

        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT 1 FROM public.workflow_step_instances WHERE instance_id = {instanceId} ORDER BY step_order FOR UPDATE NOWAIT",
            token);
    }

    private static bool IsConcurrencyPostgresError(PostgresException ex) =>
        ex.SqlState is PostgresErrorCodes.LockNotAvailable
            or PostgresErrorCodes.DeadlockDetected
            or PostgresErrorCodes.SerializationFailure
            or PostgresErrorCodes.UniqueViolation
            or PostgresErrorCodes.ForeignKeyViolation;

    private static ConflictException CreateConcurrencyConflictException(PostgresException ex) =>
        ex.SqlState switch
        {
            PostgresErrorCodes.LockNotAvailable => new ConflictException(
                "Bước duyệt đang được xử lý đồng thời bởi yêu cầu khác. Vui lòng tải lại hồ sơ trước khi thao tác."),
            PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.SerializationFailure => new ConflictException(
                "Xung đột xử lý đồng thời trên bước duyệt. Vui lòng tải lại hồ sơ và kiểm tra trạng thái mới nhất."),
            _ => new ConflictException(
                "Dữ liệu workflow hoặc người duyệt đã thay đổi đồng thời. Vui lòng tải lại hồ sơ.")
        };

    private async Task PublishDecisionOutboxEventAsync(
        DecisionEventEnvelope execution,
        Guid actorId,
        string? comment,
        CancellationToken ct)
    {
        if (outboxPublisher is null)
        {
            return;
        }

        var result = execution.Result;

        if (result.CurrentStepInstanceId.HasValue && result.CurrentAssigneeUserId.HasValue)
        {
            await outboxPublisher.EnqueueAsync(
                OutboxEventTypes.WorkflowStepAssigned,
                new
                {
                    workflowInstanceId = result.WorkflowInstanceId,
                    stepInstanceId = result.CurrentStepInstanceId.Value,
                    stepOrder = result.CurrentStepOrder ?? (execution.CurrentStepOrder + 1),
                    stepName = execution.NextStepName,
                    entityType = execution.EntityType,
                    entityId = execution.EntityId,
                    assigneeUserId = result.CurrentAssigneeUserId.Value,
                    startedByUserId = execution.StartedByUserId,
                    actorUserId = actorId,
                    isSubmission = false,
                    comment,
                    occurredAt = result.ActedAt
                },
                aggregateId: execution.EntityId,
                idempotencyKey: $"workflow-step-assigned:{result.WorkflowInstanceId:N}:{result.CurrentStepInstanceId.Value:N}",
                ct: ct);
            return;
        }

        var outcomeEventType = result.WorkflowStatus switch
        {
            nameof(WorkflowInstanceStatus.Approved) => OutboxEventTypes.WorkflowApproved,
            nameof(WorkflowInstanceStatus.Rejected) => OutboxEventTypes.WorkflowRejected,
            nameof(WorkflowInstanceStatus.RevisionRequested) => OutboxEventTypes.WorkflowRevisionRequested,
            _ => null
        };

        if (outcomeEventType is null)
        {
            return;
        }

        await outboxPublisher.EnqueueAsync(
            outcomeEventType,
            new
            {
                workflowInstanceId = result.WorkflowInstanceId,
                stepInstanceId = result.StepInstanceId,
                stepOrder = execution.CurrentStepOrder,
                stepName = execution.CurrentStepName,
                entityType = execution.EntityType,
                entityId = execution.EntityId,
                startedByUserId = execution.StartedByUserId,
                actorUserId = actorId,
                outcome = result.WorkflowStatus,
                comment,
                occurredAt = result.CompletedAt ?? result.ActedAt
            },
            aggregateId: execution.EntityId,
            idempotencyKey: $"workflow-outcome:{result.WorkflowInstanceId:N}:{result.WorkflowStatus}",
            ct: ct);
    }

    private sealed record DecisionEventEnvelope(
        WorkflowDecisionResultDto Result,
        string EntityType,
        Guid EntityId,
        Guid StartedByUserId,
        int CurrentStepOrder,
        string CurrentStepName,
        string? NextStepName);

    private static WorkflowHistory History(WorkflowInstance instance, WorkflowStepInstance step, WorkflowAction action,
        Guid actor, WorkflowStepStatus from, string? comment, DateTimeOffset now) => new()
    {
        InstanceId = instance.Id, StepInstanceId = step.Id, Action = action, ActorUserId = actor,
        FromStatus = from.ToString(), ToStatus = step.Status.ToString(), Comment = comment, OccurredAt = now
    };
}
