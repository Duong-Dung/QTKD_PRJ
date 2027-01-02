using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace Qtkd.Modules.Workflow.DTOs;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class WorkflowDecisionRequest
{
    [Required] public Guid? StepInstanceId { get; set; }
    [MaxLength(1000)] public string? Comment { get; set; }
    public uint? ExpectedRowVersion { get; set; }
}

public sealed record WorkflowDecisionResultDto(
    Guid WorkflowInstanceId, Guid StepInstanceId, Guid HistoryId, string Action, string StepStatus,
    string WorkflowStatus, int? CurrentStepOrder, Guid? CurrentStepInstanceId, Guid? CurrentAssigneeUserId,
    DateTimeOffset ActedAt, DateTimeOffset? CompletedAt, IReadOnlyList<Guid> CancelledStepInstanceIds);
