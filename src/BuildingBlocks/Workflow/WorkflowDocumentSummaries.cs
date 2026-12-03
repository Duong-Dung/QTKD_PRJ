namespace Qtkd.BuildingBlocks.Workflow;

public sealed record WorkflowDocumentReference(string EntityType, Guid EntityId);

public sealed record WorkflowDocumentSummary(
    string EntityType, Guid EntityId, string EntityCode,
    Guid ContractId, string ContractCode, Guid CustomerId, string? CustomerName);

/// <summary>Read-only batch adapter; callers pass only references authorized for the current page.</summary>
public interface IWorkflowDocumentSummaryLookup
{
    Task<IReadOnlyDictionary<WorkflowDocumentReference, WorkflowDocumentSummary>> GetSummariesAsync(
        IReadOnlyCollection<WorkflowDocumentReference> references, CancellationToken ct = default);
}
