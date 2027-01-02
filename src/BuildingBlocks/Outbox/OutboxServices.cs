using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Qtkd.BuildingBlocks.Persistence;

namespace Qtkd.BuildingBlocks.Outbox;

public static class OutboxEventTypes
{
    public const string ESignSessionRequested = "ESign.SessionRequested";
    public const string ESignSessionSigned = "ESign.SessionSigned";
    public const string ESignSessionFailed = "ESign.SessionFailed";
    public const string ESignSessionCancelled = "ESign.SessionCancelled";

    // Workflow & Approval events (TASK-102)
    public const string WorkflowStepAssigned = "Workflow.StepAssigned";
    public const string WorkflowApproved = "Workflow.Approved";
    public const string WorkflowRejected = "Workflow.Rejected";
    public const string WorkflowRevisionRequested = "Workflow.RevisionRequested";
}

public interface IOutboxPublisher
{
    Task<OutboxMessage> EnqueueAsync(
        string eventType,
        object payload,
        Guid? aggregateId = null,
        string? idempotencyKey = null,
        CancellationToken ct = default);
}

public interface IOutboxEventHandler
{
    string EventType { get; }
    Task HandleAsync(OutboxMessage message, CancellationToken ct = default);
}

public sealed record OutboxProcessSummary(
    int PickedCount,
    int ProcessedCount,
    int RetriedCount,
    int DeadLetteredCount);

public sealed class OutboxPublisher(
    OutboxDbContext dbContext,
    IOptions<OutboxOptions> options,
    TimeProvider clock) : IOutboxPublisher
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    public async Task<OutboxMessage> EnqueueAsync(
        string eventType,
        object payload,
        Guid? aggregateId = null,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(eventType))
        {
            throw new ArgumentException("EventType không được để trống.", nameof(eventType));
        }

        var normalizedKey = string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey.Trim();
        if (normalizedKey is not null)
        {
            var existing = await dbContext.Messages
                .AsNoTracking()
                .FirstOrDefaultAsync(m => m.IdempotencyKey == normalizedKey, ct);
            if (existing is not null)
            {
                return existing;
            }
        }

        var now = clock.GetUtcNow().ToUniversalTime();
        var message = new OutboxMessage
        {
            Id = Guid.CreateVersion7(),
            EventType = eventType.Trim(),
            AggregateId = aggregateId,
            Payload = payload is string rawJson ? rawJson : JsonSerializer.Serialize(payload, SerializerOptions),
            IdempotencyKey = normalizedKey,
            Status = OutboxMessageStatus.Pending,
            RetryCount = 0,
            MaxRetries = Math.Max(1, options.Value.MaxRetries),
            NextRetryAt = now,
            CreatedAt = now
        };

        dbContext.Messages.Add(message);
        await dbContext.SaveChangesAsync(ct);
        return message;
    }
}

/// <summary>
/// Bộ xử lý Outbox với cơ chế retry backoff lũy thừa (APR-07).
/// Có thể gọi trực tiếp trong test hoặc chạy tự động qua <see cref="OutboxProcessorHostedService"/>.
/// </summary>
public sealed class OutboxProcessor(
    OutboxDbContext dbContext,
    IEnumerable<IOutboxEventHandler> handlers,
    IOptions<OutboxOptions> options,
    TimeProvider clock,
    ILogger<OutboxProcessor> logger)
{
    public async Task<OutboxProcessSummary> ProcessDueMessagesAsync(CancellationToken ct = default)
    {
        var now = clock.GetUtcNow().ToUniversalTime();
        var batchSize = Math.Clamp(options.Value.BatchSize, 1, 200);
        var baseDelaySeconds = Math.Max(1, options.Value.BaseRetryDelaySeconds);

        var dueMessages = await dbContext.Messages
            .Where(m =>
                (m.Status == OutboxMessageStatus.Pending
                 || m.Status == OutboxMessageStatus.Failed
                 || m.Status == OutboxMessageStatus.Processing)
                && (m.NextRetryAt == null || m.NextRetryAt <= now))
            .OrderBy(m => m.CreatedAt)
            .ThenBy(m => m.Id)
            .Take(batchSize)
            .ToListAsync(ct);

        if (dueMessages.Count == 0)
        {
            return new OutboxProcessSummary(0, 0, 0, 0);
        }

        var handlersByEvent = handlers
            .GroupBy(h => h.EventType, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        var processedCount = 0;
        var retriedCount = 0;
        var deadLetteredCount = 0;

        foreach (var message in dueMessages)
        {
            ct.ThrowIfCancellationRequested();

            // Đánh dấu Processing trước khi thực thi (nếu tiến trình tắt đột ngột giữa chừng,
            // NextRetryAt vẫn <= now nên worker khởi động lại sẽ xử lý tiếp, không mất sự kiện).
            message.Status = OutboxMessageStatus.Processing;
            message.UpdatedAt = now;
            await dbContext.SaveChangesAsync(ct);

            try
            {
                if (handlersByEvent.TryGetValue(message.EventType, out var eventHandlers))
                {
                    foreach (var handler in eventHandlers)
                    {
                        await handler.HandleAsync(message, ct);
                    }
                }
                else
                {
                    logger.LogDebug(
                        "Không có handler đăng ký cho Outbox EventType {EventType} (MessageId={MessageId}); đánh dấu Processed.",
                        message.EventType,
                        message.Id);
                }

                var doneAt = clock.GetUtcNow().ToUniversalTime();
                message.Status = OutboxMessageStatus.Processed;
                message.ProcessedAt = doneAt;
                message.NextRetryAt = null;
                message.LastError = null;
                message.UpdatedAt = doneAt;
                await dbContext.SaveChangesAsync(ct);
                processedCount++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                var failedAt = clock.GetUtcNow().ToUniversalTime();
                message.RetryCount++;
                message.LastError = ex.Message.Length > 2000 ? ex.Message[..2000] : ex.Message;
                message.UpdatedAt = failedAt;

                if (message.RetryCount >= message.MaxRetries)
                {
                    message.Status = OutboxMessageStatus.DeadLettered;
                    message.NextRetryAt = null;
                    deadLetteredCount++;
                    logger.LogError(
                        ex,
                        "Outbox message {MessageId} ({EventType}) vượt quá {MaxRetries} lần thử lại -> DeadLettered.",
                        message.Id,
                        message.EventType,
                        message.MaxRetries);
                }
                else
                {
                    // Exponential backoff: baseDelay * 2^(retryCount - 1), giới hạn tối đa 30 phút
                    var backoffSeconds = Math.Min(
                        1800,
                        baseDelaySeconds * Math.Pow(2, message.RetryCount - 1));
                    message.Status = OutboxMessageStatus.Failed;
                    message.NextRetryAt = failedAt.AddSeconds(backoffSeconds);
                    retriedCount++;
                    logger.LogWarning(
                        ex,
                        "Outbox message {MessageId} ({EventType}) lỗi lần {RetryCount}/{MaxRetries}. Thử lại lúc {NextRetryAt:O}.",
                        message.Id,
                        message.EventType,
                        message.RetryCount,
                        message.MaxRetries,
                        message.NextRetryAt);
                }

                await dbContext.SaveChangesAsync(ct);
            }
        }

        return new OutboxProcessSummary(dueMessages.Count, processedCount, retriedCount, deadLetteredCount);
    }
}

/// <summary>
/// Background Worker định kỳ đọc bảng outbox_messages và retry sự kiện (TASK-99).
/// </summary>
public sealed class OutboxProcessorHostedService(
    IServiceScopeFactory scopeFactory,
    IOptions<OutboxOptions> options,
    ILogger<OutboxProcessorHostedService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
        {
            logger.LogInformation("OutboxProcessorHostedService đang tắt theo cấu hình Outbox:Enabled=false.");
            return;
        }

        var interval = TimeSpan.FromSeconds(Math.Clamp(options.Value.PollingIntervalSeconds, 1, 300));
        logger.LogInformation("OutboxProcessorHostedService đã khởi động (chu kỳ {Seconds}s).", interval.TotalSeconds);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var processor = scope.ServiceProvider.GetRequiredService<OutboxProcessor>();
                await processor.ProcessDueMessagesAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Lỗi ngoài dự kiến trong vòng lặp OutboxProcessorHostedService.");
            }

            try
            {
                await Task.Delay(interval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}

public static class OutboxServiceCollectionExtensions
{
    public static IServiceCollection AddQtkdOutbox(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection")
            ?? PostgresDbContextOptions.FallbackConnectionString;

        services.Configure<OutboxOptions>(configuration.GetSection(OutboxOptions.SectionName));
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);

        services.AddDbContext<OutboxDbContext>(options =>
            PostgresDbContextOptions.Configure(options, connectionString, "outbox"));

        services.AddScoped<IOutboxPublisher, OutboxPublisher>();
        services.AddScoped<OutboxProcessor>();
        services.AddHostedService<OutboxProcessorHostedService>();

        return services;
    }
}
