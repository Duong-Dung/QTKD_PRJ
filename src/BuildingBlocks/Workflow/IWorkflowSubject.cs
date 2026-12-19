namespace Qtkd.BuildingBlocks.Workflow;

/// <summary>Business adapter; the shared engine retains ownership of steps, assignment and history.</summary>
public interface IWorkflowSubject
{
    string EntityType { get; }
    Task MarkSubmittedAsync(Guid entityId, Guid actorUserId, CancellationToken ct = default);
    Task ApplyOutcomeAsync(WorkflowOutcomeSyncRequest request, CancellationToken ct = default);
}
