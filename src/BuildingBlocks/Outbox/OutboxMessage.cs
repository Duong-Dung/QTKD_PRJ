using Qtkd.BuildingBlocks.Common;

namespace Qtkd.BuildingBlocks.Outbox;

public enum OutboxMessageStatus
{
    Pending = 1,
    Processing = 2,
    Processed = 3,
    Failed = 4,
    DeadLettered = 5
}

/// <summary>
/// Bảng outbox_messages cho Outbox Pattern & Worker retry sự kiện (TASK-99, APR-07).
/// </summary>
public sealed class OutboxMessage : BaseEntity
{
    public string EventType { get; set; } = string.Empty;
    public Guid? AggregateId { get; set; }
    public string Payload { get; set; } = "{}";
    public string? IdempotencyKey { get; set; }
    public OutboxMessageStatus Status { get; set; } = OutboxMessageStatus.Pending;
    public int RetryCount { get; set; }
    public int MaxRetries { get; set; } = 5;
    public DateTimeOffset? NextRetryAt { get; set; }
    public DateTimeOffset? ProcessedAt { get; set; }
    public string? LastError { get; set; }
}

public sealed class OutboxOptions
{
    public const string SectionName = "Outbox";

    public bool Enabled { get; set; } = true;
    public int PollingIntervalSeconds { get; set; } = 5;
    public int BatchSize { get; set; } = 20;
    public int BaseRetryDelaySeconds { get; set; } = 10;
    public int MaxRetries { get; set; } = 5;
}
