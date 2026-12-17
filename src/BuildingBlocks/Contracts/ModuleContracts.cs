namespace Qtkd.BuildingBlocks.Contracts;

public sealed record ContractLookupDto(
    Guid Id,
    string Code,
    Guid CustomerId,
    string Title,
    DateOnly EffectiveFrom,
    DateOnly EffectiveTo,
    string Status,
    bool IsApprovedOrActive,
    Guid OwnerUserId);

/// <summary>
/// Tra cứu thông tin hợp đồng từ các module Pricing, Production, Payments mà không tạo tham chiếu vòng.
/// </summary>
public interface IContractLookupService
{
    Task<ContractLookupDto?> GetByIdAsync(Guid contractId, CancellationToken ct = default);
}

public sealed record BillingPeriodLookupDto(
    Guid Id,
    Guid ContractId,
    string PeriodCode,
    string Name,
    DateOnly FromDate,
    DateOnly ToDate,
    bool IsClosed);

/// <summary>
/// Tra cứu kỳ thanh toán giữa Production và Payments.
/// </summary>
public interface IBillingPeriodLookupService
{
    Task<BillingPeriodLookupDto?> GetByIdAsync(Guid periodId, CancellationToken ct = default);
}

/// <summary>
/// Kiểm tra xem kỳ thanh toán có bảng thanh toán đang hoạt động (chưa hủy) hay không trước khi mở khóa.
/// </summary>
public interface IPaymentPeriodUsageChecker
{
    Task<bool> HasActiveStatementForPeriodAsync(Guid periodId, CancellationToken ct = default);
}

/// <summary>
/// Đánh dấu bảng giá đã được sử dụng khi lập bảng thanh toán (PRC-05).
/// </summary>
public interface IPricingUsageTracker
{
    Task MarkContractPriceListsUsedAsync(Guid contractId, DateOnly fromDate, DateOnly toDate, CancellationToken ct = default);
}

public sealed record DirectoryUserSummary(
    Guid Id,
    string Username,
    string FullName,
    Guid DepartmentId,
    string DepartmentCode,
    IReadOnlyList<Guid> RoleIds,
    bool IsActive);

/// <summary>
/// Tra cứu người dùng liên module cho Workflow (giải quyết người duyệt theo vai trò/phòng ban và hiển thị timeline).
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

    Task<Guid?> ResolveValidActorOrDefaultAsync(Guid? preferredUserId, CancellationToken ct = default);
}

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

public sealed record WorkflowStepTimelineDto(
    Guid StepInstanceId,
    int StepOrder,
    string StepName,
    string Status,
    Guid AssigneeUserId,
    string AssigneeName,
    Guid? ActedByUserId,
    string? ActedByName,
    DateTimeOffset? ActedAt,
    string? Comment);

public sealed record WorkflowHistoryItemDto(
    Guid Id,
    string Action,
    Guid ActorUserId,
    string ActorName,
    string? FromStatus,
    string? ToStatus,
    string? Comment,
    DateTimeOffset OccurredAt);

public sealed record WorkflowTimelineDto(
    Guid InstanceId,
    string EntityType,
    Guid EntityId,
    string Status,
    int CurrentStepOrder,
    DateTimeOffset StartedAt,
    DateTimeOffset? CompletedAt,
    IReadOnlyList<WorkflowStepTimelineDto> Steps,
    IReadOnlyList<WorkflowHistoryItemDto> History);

/// <summary>
/// Giao tiếp giữa các module nghiệp vụ (Payments/Pricing/Contracts) và Workflow Engine.
/// </summary>
public interface IModuleWorkflowService
{
    Task<WorkflowSubmissionResult> SubmitAsync(WorkflowSubmissionRequest request, CancellationToken ct = default);
    Task<WorkflowTimelineDto?> GetTimelineAsync(string entityType, Guid entityId, CancellationToken ct = default);
    Task<WorkflowTimelineDto> ApproveAsync(Guid instanceId, Guid actorUserId, string? comment, CancellationToken ct = default);
    Task<WorkflowTimelineDto> RejectAsync(Guid instanceId, Guid actorUserId, string reason, CancellationToken ct = default);
}

/// <summary>
/// Đồng bộ trạng thái hồ sơ nghiệp vụ khi quy trình Workflow có kết quả.
/// </summary>
public interface IWorkflowEntityStatusSyncHandler
{
    string EntityType { get; }
    Task SyncOutcomeAsync(Guid entityId, string outcome, Guid actorUserId, string? reason, CancellationToken ct = default);
}
