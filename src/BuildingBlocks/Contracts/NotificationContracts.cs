namespace Qtkd.BuildingBlocks.Contracts;

/// <summary>
/// Thông tin ngữ cảnh hồ sơ dùng để dựng tiêu đề, nội dung và xác định người nhận thông báo (TASK-102).
/// </summary>
public sealed record NotificationDocumentContext(
    string EntityType,
    Guid EntityId,
    string? DocumentCode,
    string? Title,
    Guid? ContractId,
    IReadOnlyList<Guid> OwnerUserIds,
    IReadOnlyList<Guid> PaymentOwnerUserIds);

/// <summary>
/// Bản ghi hợp đồng sắp hết hạn dùng cho job nhắc nhở tự động (TASK-102).
/// </summary>
public sealed record ExpiringContractSnapshot(
    Guid ContractId,
    string Code,
    string Title,
    string? CustomerName,
    DateOnly EffectiveTo,
    Guid OwnerUserId,
    Guid? PaymentOwnerUserId,
    Guid? CreatedBy);

/// <summary>
/// Adapter đọc thông tin hồ sơ &amp; hợp đồng sắp hết hạn cho module Notification mà không tạo tham chiếu vòng giữa các module.
/// </summary>
public interface INotificationDocumentLookup
{
    Task<NotificationDocumentContext?> GetDocumentContextAsync(
        string entityType,
        Guid entityId,
        CancellationToken ct = default);

    Task<IReadOnlyList<ExpiringContractSnapshot>> GetExpiringContractsAsync(
        DateOnly effectiveDate,
        int maxThresholdDays,
        CancellationToken ct = default);
}

public sealed class NullNotificationDocumentLookup : INotificationDocumentLookup
{
    public static readonly NullNotificationDocumentLookup Instance = new();

    public Task<NotificationDocumentContext?> GetDocumentContextAsync(
        string entityType,
        Guid entityId,
        CancellationToken ct = default)
        => Task.FromResult<NotificationDocumentContext?>(null);

    public Task<IReadOnlyList<ExpiringContractSnapshot>> GetExpiringContractsAsync(
        DateOnly effectiveDate,
        int maxThresholdDays,
        CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<ExpiringContractSnapshot>>(Array.Empty<ExpiringContractSnapshot>());
}
