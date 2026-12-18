using System.ComponentModel.DataAnnotations;

namespace Qtkd.Modules.Workflow.DTOs;

public sealed class WorkflowInboxQuery
{
    [Range(1, int.MaxValue)] public int PageIndex { get; set; } = 1;
    [Range(1, 100)] public int PageSize { get; set; } = 20;
    public string? EntityType { get; set; }
    public string View { get; set; } = "Pending";
}

public sealed class WorkflowInboxItemDto
{
    public Guid StepInstanceId { get; init; }
    public Guid WorkflowInstanceId { get; init; }
    public string EntityType { get; init; } = "";
    public Guid EntityId { get; init; }
    public int StepOrder { get; init; }
    public string StepName { get; init; } = "";
    public string Status { get; init; } = "Pending";
    public string? EntityCode { get; init; }
    public Guid? ContractId { get; init; }
    public string? ContractCode { get; init; }
    public Guid? CustomerId { get; init; }
    public string? CustomerName { get; init; }
    public bool DocumentSummaryAvailable { get; init; }
    public Guid SubmittedByUserId { get; init; }
    public string? SubmittedByUsername { get; init; }
    public string? SubmittedByFullName { get; init; }
    public DateTimeOffset SubmittedAt { get; init; }
    public DateTimeOffset? ActedAt { get; init; }
}
