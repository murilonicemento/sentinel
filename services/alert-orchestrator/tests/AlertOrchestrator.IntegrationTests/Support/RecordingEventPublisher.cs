using System.Collections.Concurrent;
using AlertOrchestrator.Application.Interfaces.Messaging;

namespace AlertOrchestrator.IntegrationTests.Support;

/// <summary>Replaces the Kafka publisher in API tests and keeps every published event for assertions.</summary>
public sealed class RecordingEventPublisher : IEventPublisher
{
    private readonly ConcurrentQueue<object> _events = new();

    public IReadOnlyCollection<object> Events => _events.ToArray();

    public Task PublishAsync<T>(T @event, CancellationToken cancellationToken = default) where T : class
    {
        _events.Enqueue(@event);
        return Task.CompletedTask;
    }
}
