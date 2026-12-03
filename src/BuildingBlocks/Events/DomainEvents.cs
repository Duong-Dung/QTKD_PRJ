using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Qtkd.BuildingBlocks.Events;

/// <summary>
/// Sự kiện miền phát sinh khi trạng thái nghiệp vụ thay đổi.
/// </summary>
public interface IDomainEvent
{
    DateTimeOffset OccurredAt { get; }
}

public interface IDomainEventHandler<in TEvent> where TEvent : IDomainEvent
{
    Task HandleAsync(TEvent domainEvent, CancellationToken ct = default);
}

public interface IDomainEventPublisher
{
    Task PublishAsync<TEvent>(TEvent domainEvent, CancellationToken ct = default) where TEvent : IDomainEvent;
}

public sealed class InProcessDomainEventPublisher : IDomainEventPublisher
{
    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<InProcessDomainEventPublisher> _logger;

    public InProcessDomainEventPublisher(
        IServiceProvider serviceProvider,
        ILogger<InProcessDomainEventPublisher> logger)
    {
        _serviceProvider = serviceProvider;
        _logger = logger;
    }

    public async Task PublishAsync<TEvent>(TEvent domainEvent, CancellationToken ct = default)
        where TEvent : IDomainEvent
    {
        var handlers = _serviceProvider.GetServices<IDomainEventHandler<TEvent>>();
        foreach (var handler in handlers)
        {
            _logger.LogDebug("Đang xử lý domain event {EventType} với handler {HandlerType}",
                typeof(TEvent).Name, handler.GetType().Name);
            await handler.HandleAsync(domainEvent, ct);
        }
    }
}

public sealed class NoOpDomainEventPublisher : IDomainEventPublisher
{
    public static readonly NoOpDomainEventPublisher Instance = new();

    public Task PublishAsync<TEvent>(TEvent domainEvent, CancellationToken ct = default)
        where TEvent : IDomainEvent => Task.CompletedTask;
}

public sealed record ContractStatusChangedEvent(
    Guid ContractId,
    string ContractCode,
    string FromStatus,
    string ToStatus,
    Guid? ActorUserId,
    string? Reason,
    DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record AddendumStatusChangedEvent(
    Guid AddendumId,
    Guid ContractId,
    string AddendumCode,
    string FromStatus,
    string ToStatus,
    Guid? ActorUserId,
    string? Reason,
    DateTimeOffset OccurredAt) : IDomainEvent;
