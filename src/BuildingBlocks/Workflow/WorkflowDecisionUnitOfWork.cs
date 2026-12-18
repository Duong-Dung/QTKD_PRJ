namespace Qtkd.BuildingBlocks.Workflow;

/// <summary>Composition boundary for atomic workflow submission/decisions and business status updates.</summary>
public interface IWorkflowDecisionUnitOfWork
{
    Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken ct = default);
}
