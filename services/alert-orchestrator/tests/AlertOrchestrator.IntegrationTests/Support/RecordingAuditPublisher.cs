using System.Collections.Concurrent;
using Sentinel.Auditing;

namespace AlertOrchestrator.IntegrationTests.Support;

public sealed class RecordingAuditPublisher : IAuditEventPublisher
{
    public ConcurrentQueue<AuditEventEnvelope> Published { get; } = new();

    public Task PublishAsync(AuditEventEnvelope envelope, CancellationToken cancellationToken)
    {
        Published.Enqueue(envelope);
        return Task.CompletedTask;
    }
}
