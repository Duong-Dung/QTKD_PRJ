namespace Qtkd.BuildingBlocks.Workflow;

public sealed record WorkflowSubmissionRequest(
    string EntityType,
    Guid EntityId,
    Guid SubmittedByUserId,
    string? IdempotencyKey = null,
    string? Comment = null);

public sealed record WorkflowSubmissionResult(
    Guid WorkflowInstanceId,
    int CurrentStepOrder,
    Guid CurrentAssigneeUserId,
    string Status,
    bool IsIdempotentReplay = false);

/// <summary>
/// Interface giao tiếp nội bộ từ Contracts (hoặc các module nghiệp vụ) tới Workflow Engine.
/// </summary>
public interface IWorkflowSubmissionClient
{
    Task<WorkflowSubmissionResult> SubmitAsync(WorkflowSubmissionRequest request, CancellationToken ct = default);

    Task<WorkflowSubmissionResult?> FindByIdempotencyKeyAsync(
        Guid userId,
        string idempotencyKey,
        string? entityType = null,
        Guid? entityId = null,
        CancellationToken ct = default);

    Task RollbackSubmissionAsync(
        Guid workflowInstanceId,
        Guid? userId = null,
        string? idempotencyKey = null,
        CancellationToken ct = default) => Task.CompletedTask;
}

public sealed record WorkflowOutcomeSyncRequest(
    string EntityType,
    Guid EntityId,
    string Outcome,
    Guid ActorUserId,
    string? Reason = null);

/// <summary>
/// Đồng bộ trạng thái hồ sơ nghiệp vụ (Contract/Addendum) khi Workflow có kết quả duyệt/từ chối/yêu cầu chỉnh sửa.
/// </summary>
public interface IContractStatusSyncService
{
    Task SyncStatusAsync(WorkflowOutcomeSyncRequest request, CancellationToken ct = default);
}

public sealed record DirectoryUserSummary(
    Guid Id,
    string Username,
    string FullName,
    Guid DepartmentId,
    IReadOnlyList<Guid> RoleIds,
    bool IsActive);

/// <summary>
/// Tra cứu thông tin người dùng liên module cho Workflow (giải quyết người duyệt và hiển thị timeline).
/// </summary>
public interface IUserDirectoryLookup
{
    Task<IReadOnlyList<DirectoryUserSummary>> GetActiveUsersByRoleAndDepartmentAsync(
        Guid roleId,
        Guid departmentId,
        CancellationToken ct = default);

    Task<IReadOnlyDictionary<Guid, DirectoryUserSummary>> GetUsersByIdsAsync(
        IEnumerable<Guid> userIds,
        CancellationToken ct = default);

    Task<Guid?> ResolveValidActorOrDefaultAsync(
        Guid? preferredUserId,
        CancellationToken ct = default);

    Task<(string? RoleName, string? DepartmentName)> GetRoleAndDepartmentNamesAsync(
        Guid roleId,
        Guid departmentId,
        CancellationToken ct = default) => Task.FromResult<(string?, string?)>((null, null));
}
