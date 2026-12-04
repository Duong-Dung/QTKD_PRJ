namespace Qtkd.BuildingBlocks.Workflow;

/// <summary>Composition boundary for atomic Workflow decisions and the existing business outcome adapter.</summary>
public interface IWorkflowDecisionUnitOfWork
{
    Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken ct = default);
}
