using System.ComponentModel.DataAnnotations;
using Qtkd.Modules.Workflow.Entities;

namespace Qtkd.Modules.Workflow.DTOs;

public class WorkflowDefinitionRequest
{
    public Guid? Id { get; set; }
    [Required, MaxLength(50)] public string Code { get; set; } = "";
    [Required] public WorkflowEntityType? EntityType { get; set; }
    [Required, MaxLength(150)] public string Name { get; set; } = "";
    [Range(1, int.MaxValue)] public int Version { get; set; } = 1;
    public bool IsActive { get; set; }
    [Required, MinLength(1)] public List<WorkflowStepRequest> Steps { get; set; } = [];
}

public class WorkflowStepRequest
{
    public Guid? Id { get; set; }
    [Range(1, int.MaxValue)] public int StepOrder { get; set; }
    [Required, MaxLength(150)] public string Name { get; set; } = "";
    public AssigneeType AssigneeType { get; set; } = AssigneeType.RoleInDepartment;
    public Guid? AssigneeUserId { get; set; }
    public Guid? AssigneeRoleId { get; set; }
    public Guid? AssigneeDepartmentId { get; set; }
    public OnRejectAction OnReject { get; set; } = OnRejectAction.RevisionRequested;
}

public record WorkflowStepDto(Guid Id, int StepOrder, string Name, AssigneeType AssigneeType,
    Guid? AssigneeUserId, Guid? AssigneeRoleId, Guid? AssigneeDepartmentId, OnRejectAction OnReject);
public record WorkflowConfigurationWarning(int StepOrder, string Detail);
public record WorkflowDefinitionDto(Guid Id, string Code, WorkflowEntityType EntityType, string Name,
    int Version, bool IsActive, IReadOnlyList<WorkflowStepDto> Steps,
    IReadOnlyList<WorkflowConfigurationWarning> Warnings);

public class AssigneeCountQuery
{
    [Required] public AssigneeType? AssigneeType { get; set; }
    public Guid? UserId { get; set; }
    public Guid? RoleId { get; set; }
    public Guid? DepartmentId { get; set; }
}
