using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Workflow;
using Qtkd.Modules.Workflow.Entities;
using Qtkd.Modules.Workflow.Persistence;

namespace Qtkd.Modules.Workflow.Services;

public sealed class WorkflowTimelineDto
{
    public string EntityType { get; set; } = string.Empty;
    public Guid EntityId { get; set; }
    public Guid? WorkflowInstanceId { get; set; }
    public string? WorkflowDefinitionCode { get; set; }
    public string? WorkflowDefinitionName { get; set; }
    public string InstanceStatus { get; set; } = "NotStarted";
    public int? CurrentStepOrder { get; set; }
    public IReadOnlyList<WorkflowCompletedStepDto> CompletedSteps { get; set; } = [];
    public IReadOnlyList<WorkflowInProgressStepDto> InProgressSteps { get; set; } = [];
    public IReadOnlyList<WorkflowRemainingStepDto> RemainingSteps { get; set; } = [];
}

public sealed class WorkflowCompletedStepDto
{
    public Guid StepInstanceId { get; set; }
    public int StepOrder { get; set; }
    public string StepName { get; set; } = string.Empty;
    public Guid ApproverUserId { get; set; }
    public string? ApproverUsername { get; set; }
    public string? ApproverFullName { get; set; }
    public DateTimeOffset? ActedAt { get; set; }
    public string Status { get; set; } = string.Empty;
    public string? Comment { get; set; }
}

public sealed class WorkflowInProgressStepDto
{
    public Guid StepInstanceId { get; set; }
    public int StepOrder { get; set; }
    public string StepName { get; set; } = string.Empty;
    public Guid AssigneeUserId { get; set; }
    public string? AssigneeUsername { get; set; }
    public string? AssigneeFullName { get; set; }
    public string Status { get; set; } = nameof(WorkflowStepStatus.Pending);
}

public sealed class WorkflowRemainingStepDto
{
    public Guid? StepInstanceId { get; set; }
    public Guid StepDefinitionId { get; set; }
    public int StepOrder { get; set; }
    public string StepName { get; set; } = string.Empty;
    public Guid? PlannedAssigneeUserId { get; set; }
    public string? PlannedAssigneeUsername { get; set; }
    public string? PlannedAssigneeFullName { get; set; }
    public string Status { get; set; } = nameof(WorkflowStepStatus.Waiting);
}

public sealed class WorkflowHistoryItemDto
{
    public Guid Id { get; set; }
    public Guid WorkflowInstanceId { get; set; }
    public int RoundNumber { get; set; }
    public Guid? StepInstanceId { get; set; }
    public int? StepOrder { get; set; }
    public string? StepName { get; set; }
    public string Action { get; set; } = string.Empty;
    public Guid ActorUserId { get; set; }
    public string? ActorUsername { get; set; }
    public string? ActorFullName { get; set; }
    public string? FromStatus { get; set; }
    public string? ToStatus { get; set; }
    public string? Comment { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
}

public interface IWorkflowTimelineService
{
    Task<WorkflowTimelineDto> GetTimelineAsync(string entityType, Guid entityId, CancellationToken ct = default);
    Task<IReadOnlyList<WorkflowHistoryItemDto>> GetHistoryAsync(string entityType, Guid entityId, CancellationToken ct = default);
}

public sealed class WorkflowTimelineService : IWorkflowTimelineService
{
    private readonly WorkflowDbContext _dbContext;
    private readonly IUserDirectoryLookup? _userDirectoryLookup;

    public WorkflowTimelineService(
        WorkflowDbContext dbContext,
        IUserDirectoryLookup? userDirectoryLookup = null)
    {
        _dbContext = dbContext;
        _userDirectoryLookup = userDirectoryLookup;
    }

    public async Task<WorkflowTimelineDto> GetTimelineAsync(
        string entityType,
        Guid entityId,
        CancellationToken ct = default)
    {
        var parsedEntityType = WorkflowEntityTypeParser.Parse(entityType);

        var instance = await _dbContext.WorkflowInstances
            .AsNoTracking()
            .Include(i => i.Definition!)
                .ThenInclude(d => d.Steps)
            .Include(i => i.Steps)
                .ThenInclude(s => s.StepDefinition)
            .Where(i => i.EntityType == parsedEntityType && i.EntityId == entityId)
            .OrderByDescending(i => i.StartedAt)
            .ThenByDescending(i => i.CreatedAt)
            .ThenByDescending(i => i.Id)
            .FirstOrDefaultAsync(ct);

        if (instance == null)
        {
            var activeDef = await _dbContext.WorkflowDefinitions
                .AsNoTracking()
                .Include(d => d.Steps)
                .Where(d => d.EntityType == parsedEntityType && d.IsActive)
                .OrderByDescending(d => d.Version)
                .FirstOrDefaultAsync(ct);

            var plannedUserIds = activeDef?.Steps
                .Where(s => s.AssigneeUserId.HasValue && s.AssigneeUserId.Value != Guid.Empty)
                .Select(s => s.AssigneeUserId!.Value)
                .Distinct()
                .ToList() ?? [];

            var plannedUsers = plannedUserIds.Count > 0 && _userDirectoryLookup != null
                ? await _userDirectoryLookup.GetUsersByIdsAsync(plannedUserIds, ct)
                : new Dictionary<Guid, DirectoryUserSummary>();

            return new WorkflowTimelineDto
            {
                EntityType = parsedEntityType.ToString(),
                EntityId = entityId,
                WorkflowDefinitionCode = activeDef?.Code,
                WorkflowDefinitionName = activeDef?.Name,
                InstanceStatus = "NotStarted",
                CompletedSteps = [],
                InProgressSteps = [],
                RemainingSteps = activeDef == null
                    ? []
                    : activeDef.Steps
                        .OrderBy(s => s.StepOrder)
                        .Select(s =>
                        {
                            DirectoryUserSummary? planned = null;
                            if (s.AssigneeUserId.HasValue)
                            {
                                plannedUsers.TryGetValue(s.AssigneeUserId.Value, out planned);
                            }

                            return new WorkflowRemainingStepDto
                            {
                                StepDefinitionId = s.Id,
                                StepOrder = s.StepOrder,
                                StepName = s.Name,
                                PlannedAssigneeUserId = s.AssigneeUserId,
                                PlannedAssigneeUsername = planned?.Username,
                                PlannedAssigneeFullName = planned?.FullName,
                                Status = nameof(WorkflowStepStatus.Waiting)
                            };
                        })
                        .ToList()
            };
        }

        var userIds = instance.Steps
            .SelectMany(s => new[] { s.AssigneeUserId, s.ActedByUserId ?? Guid.Empty })
            .Concat(instance.Definition?.Steps.Select(d => d.AssigneeUserId ?? Guid.Empty) ?? [])
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToList();

        var usersById = userIds.Count > 0 && _userDirectoryLookup != null
            ? await _userDirectoryLookup.GetUsersByIdsAsync(userIds, ct)
            : new Dictionary<Guid, DirectoryUserSummary>();

        var stepDefinitionsById = instance.Definition?.Steps.ToDictionary(d => d.Id)
            ?? new Dictionary<Guid, WorkflowStepDefinition>();

        var orderedStepInstances = instance.Steps.OrderBy(s => s.StepOrder).ToList();

        var completed = new List<WorkflowCompletedStepDto>();
        var inProgress = new List<WorkflowInProgressStepDto>();
        var remaining = new List<WorkflowRemainingStepDto>();

        foreach (var step in orderedStepInstances)
        {
            var stepName = step.StepDefinition?.Name
                ?? (stepDefinitionsById.TryGetValue(step.StepDefinitionId, out var def) ? def.Name : $"Bước {step.StepOrder}");

            if (step.Status is WorkflowStepStatus.Approved or WorkflowStepStatus.Rejected or WorkflowStepStatus.RevisionRequested)
            {
                var actorId = step.ActedByUserId ?? step.AssigneeUserId;
                usersById.TryGetValue(actorId, out var actor);
                completed.Add(new WorkflowCompletedStepDto
                {
                    StepInstanceId = step.Id,
                    StepOrder = step.StepOrder,
                    StepName = stepName,
                    ApproverUserId = actorId,
                    ApproverUsername = actor?.Username,
                    ApproverFullName = actor?.FullName,
                    ActedAt = step.ActedAt,
                    Status = step.Status.ToString(),
                    Comment = step.Comment
                });
            }
            else if (step.Status == WorkflowStepStatus.Pending)
            {
                usersById.TryGetValue(step.AssigneeUserId, out var assignee);
                inProgress.Add(new WorkflowInProgressStepDto
                {
                    StepInstanceId = step.Id,
                    StepOrder = step.StepOrder,
                    StepName = stepName,
                    AssigneeUserId = step.AssigneeUserId,
                    AssigneeUsername = assignee?.Username,
                    AssigneeFullName = assignee?.FullName,
                    Status = step.Status.ToString()
                });
            }
            else if (instance.Status == WorkflowInstanceStatus.Running)
            {
                usersById.TryGetValue(step.AssigneeUserId, out var planned);
                remaining.Add(new WorkflowRemainingStepDto
                {
                    StepInstanceId = step.Id,
                    StepDefinitionId = step.StepDefinitionId,
                    StepOrder = step.StepOrder,
                    StepName = stepName,
                    PlannedAssigneeUserId = step.AssigneeUserId == Guid.Empty ? null : step.AssigneeUserId,
                    PlannedAssigneeUsername = planned?.Username,
                    PlannedAssigneeFullName = planned?.FullName,
                    Status = step.Status.ToString()
                });
            }
        }

        // Bổ sung các bước trong WorkflowDefinition chưa được tạo instance (nếu tạo lazy từng bước khi đang chạy)
        var instantiatedOrders = orderedStepInstances.Select(s => s.StepOrder).ToHashSet();
        if (instance.Status == WorkflowInstanceStatus.Running && instance.Definition != null)
        {
            foreach (var stepDef in instance.Definition.Steps.OrderBy(d => d.StepOrder))
            {
                if (instantiatedOrders.Contains(stepDef.StepOrder))
                {
                    continue;
                }

                DirectoryUserSummary? planned = null;
                if (stepDef.AssigneeUserId.HasValue)
                {
                    usersById.TryGetValue(stepDef.AssigneeUserId.Value, out planned);
                }

                remaining.Add(new WorkflowRemainingStepDto
                {
                    StepDefinitionId = stepDef.Id,
                    StepOrder = stepDef.StepOrder,
                    StepName = stepDef.Name,
                    PlannedAssigneeUserId = stepDef.AssigneeUserId,
                    PlannedAssigneeUsername = planned?.Username,
                    PlannedAssigneeFullName = planned?.FullName,
                    Status = nameof(WorkflowStepStatus.Waiting)
                });
            }
        }

        return new WorkflowTimelineDto
        {
            EntityType = instance.EntityType.ToString(),
            EntityId = instance.EntityId,
            WorkflowInstanceId = instance.Id,
            WorkflowDefinitionCode = instance.Definition?.Code,
            WorkflowDefinitionName = instance.Definition?.Name,
            InstanceStatus = instance.Status.ToString(),
            CurrentStepOrder = instance.Status == WorkflowInstanceStatus.Running ? instance.CurrentStepOrder : null,
            CompletedSteps = completed,
            InProgressSteps = inProgress,
            RemainingSteps = remaining.OrderBy(r => r.StepOrder).ToList()
        };
    }

    public async Task<IReadOnlyList<WorkflowHistoryItemDto>> GetHistoryAsync(
        string entityType,
        Guid entityId,
        CancellationToken ct = default)
    {
        var parsedEntityType = WorkflowEntityTypeParser.Parse(entityType);

        var instances = await _dbContext.WorkflowInstances
            .AsNoTracking()
            .Where(i => i.EntityType == parsedEntityType && i.EntityId == entityId)
            .OrderBy(i => i.StartedAt)
            .ThenBy(i => i.CreatedAt)
            .ThenBy(i => i.Id)
            .Select(i => new { i.Id })
            .ToListAsync(ct);

        if (instances.Count == 0)
        {
            return [];
        }

        var roundByInstanceId = instances
            .Select((item, idx) => new { item.Id, Round = idx + 1 })
            .ToDictionary(x => x.Id, x => x.Round);
        var instanceIds = instances.Select(i => i.Id).ToList();

        var records = await _dbContext.WorkflowHistory
            .AsNoTracking()
            .Include(h => h.StepInstance!)
                .ThenInclude(s => s.StepDefinition)
            .Where(h => instanceIds.Contains(h.InstanceId))
            .OrderByDescending(h => h.OccurredAt)
            .ThenByDescending(h => h.Id)
            .ToListAsync(ct);

        if (records.Count == 0)
        {
            return [];
        }

        var actorIds = records
            .Select(r => r.ActorUserId)
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToList();

        var usersById = actorIds.Count > 0 && _userDirectoryLookup != null
            ? await _userDirectoryLookup.GetUsersByIdsAsync(actorIds, ct)
            : new Dictionary<Guid, DirectoryUserSummary>();

        return records.Select(h =>
        {
            usersById.TryGetValue(h.ActorUserId, out var actor);
            return new WorkflowHistoryItemDto
            {
                Id = h.Id,
                WorkflowInstanceId = h.InstanceId,
                RoundNumber = roundByInstanceId.GetValueOrDefault(h.InstanceId, 1),
                StepInstanceId = h.StepInstanceId,
                StepOrder = h.StepInstance?.StepOrder,
                StepName = h.StepInstance?.StepDefinition?.Name,
                Action = h.Action.ToString(),
                ActorUserId = h.ActorUserId,
                ActorUsername = actor?.Username,
                ActorFullName = actor?.FullName,
                FromStatus = h.FromStatus,
                ToStatus = h.ToStatus,
                Comment = h.Comment,
                OccurredAt = h.OccurredAt
            };
        }).ToList();
    }
}
