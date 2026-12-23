using System.Collections.Concurrent;
using AlertOrchestrator.Infrastructure.Metering;

namespace AlertOrchestrator.IntegrationTests.Metering;

/// <summary>Takes the place of Kafka for the API request usage in the test host.</summary>
public sealed class RecordingUsageSink : IApiRequestUsageSink
{
    private readonly ConcurrentQueue<ApiRequestUsageEvent> _published = new();

    public IReadOnlyList<ApiRequestUsageEvent> Published => _published.ToList();

    public Task PublishAsync(ApiRequestUsageEvent usage, CancellationToken cancellationToken)
    {
        _published.Enqueue(usage);
        return Task.CompletedTask;
    }
}
