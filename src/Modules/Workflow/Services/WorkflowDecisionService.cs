using Microsoft.EntityFrameworkCore;
using Npgsql;
using Qtkd.BuildingBlocks.Contracts;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.BuildingBlocks.Workflow;
using Qtkd.Modules.Workflow.DTOs;
using Qtkd.Modules.Workflow.Entities;
using Qtkd.Modules.Workflow.Persistence;

namespace Qtkd.Modules.Workflow.Services;

public sealed class WorkflowDecisionService(WorkflowDbContext db, IUserDirectoryLookup users,
    IWorkflowAssigneeResolver resolver, IContractStatusSyncService outcomes, IWorkflowDecisionUnitOfWork unitOfWork,
    IEnumerable<IWorkflowSubject>? subjects = null,
    IEnumerable<IWorkflowEntityStatusSyncHandler>? entitySyncHandlers = null)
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
            return await unitOfWork.ExecuteAsync(async token =>
            {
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

                var next = action == WorkflowAction.Approve ? steps.FirstOrDefault(x => x.StepOrder > current.StepOrder) : null;
                Guid? nextAssignee = null;
                if (next != null)
                {
                    // Re-resolve with TASK-67 at activation, using the frozen definition version.
                    var pendingCounts = await resolver.LoadPendingCountsAsync(token);
                    pendingCounts[actorId] = Math.Max(0, pendingCounts.GetValueOrDefault(actorId) - 1);
                    nextAssignee = await resolver.ResolveAssigneeUserIdAsync(definitions.Single(x => x.Id == next.StepDefinitionId), pendingCounts, ct: token);
                }
                var now = DateTimeOffset.UtcNow;
                var previous = current.Status;
                current.Status = action switch
                {
                    WorkflowAction.Approve => WorkflowStepStatus.Approved,
                    WorkflowAction.Reject => WorkflowStepStatus.Rejected,
                    _ => WorkflowStepStatus.RevisionRequested
                };
                current.ActedByUserId = actorId; current.ActedAt = now; current.Comment = comment; current.UpdatedBy = actorId;
                instance.UpdatedBy = actorId; instance.UpdatedAt = now; // Touch xmin even before changing CurrentStepOrder.
                var cancelled = new List<Guid>();
                if (action != WorkflowAction.Approve)
                {
                    instance.Status = action == WorkflowAction.Reject ? WorkflowInstanceStatus.Rejected : WorkflowInstanceStatus.RevisionRequested;
                    foreach (var remaining in steps.Where(x => x.StepOrder > current.StepOrder))
                    {
                        var oldStatus = remaining.Status;
                        remaining.Status = WorkflowStepStatus.Cancelled; remaining.UpdatedBy = actorId;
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
                    next.AssigneeUserId = nextAssignee!.Value; next.Status = WorkflowStepStatus.Pending; next.UpdatedBy = actorId;
                    instance.CurrentStepOrder = next.StepOrder;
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

                return new WorkflowDecisionResultDto(instance.Id, current.Id, history.Id, action.ToString(), current.Status.ToString(), instance.Status.ToString(),
                    next?.StepOrder, next?.Id, nextAssignee, now, instance.CompletedAt, cancelled);
            }, ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("Hồ sơ đã được xử lý/thay đổi bởi yêu cầu khác. Hãy tải lại trước khi thao tác.");
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.ForeignKeyViolation })
        {
            throw new ConflictException("Dữ liệu workflow hoặc người duyệt đã thay đổi đồng thời. Hãy tải lại hồ sơ.");
        }
    }

    private static WorkflowHistory History(WorkflowInstance instance, WorkflowStepInstance step, WorkflowAction action,
        Guid actor, WorkflowStepStatus from, string? comment, DateTimeOffset now) => new()
    {
        InstanceId = instance.Id, StepInstanceId = step.Id, Action = action, ActorUserId = actor,
        FromStatus = from.ToString(), ToStatus = step.Status.ToString(), Comment = comment, OccurredAt = now
    };
}
