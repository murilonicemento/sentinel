using System.Collections.Concurrent;
using System.Text.Json;
using Confluent.Kafka;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using AlertOrchestrator.Application.Metering;
using AlertOrchestrator.Infrastructure.Messaging;

namespace AlertOrchestrator.Infrastructure.Metering;

/// <summary>
/// Adds up the API requests of each tenant in memory and, every interval, publishes one <c>TenantUsageEvent</c> per
/// tenant with the requests counted since the last publication (ADR-0016). A batch that fails to publish is kept with
/// its <c>EventId</c> and sent again first, so tenants-billing counts it once. Counts not yet published are lost if
/// the process crashes; a normal shutdown publishes them.
/// </summary>
public sealed class ApiRequestMeter : BackgroundService, IApiRequestMeter
{
    private static readonly TimeSpan FinalFlushTimeout = TimeSpan.FromSeconds(5);

    private readonly ConcurrentDictionary<Guid, long> _counts = new();
    private readonly IApiRequestUsageSink _sink;
    private readonly TimeSpan _interval;
    private readonly ILogger<ApiRequestMeter> _logger;
    // Not disposed: the container may dispose the meter before the host stops it, and the final flush still needs it.
    private readonly SemaphoreSlim _flushing = new(1, 1);
    private List<ApiRequestUsageEvent> _pending = [];

    public ApiRequestMeter(IApiRequestUsageSink sink, TimeSpan interval, ILogger<ApiRequestMeter> logger)
    {
        _sink = sink;
        _interval = interval;
        _logger = logger;
    }

    public void Count(Guid tenantId)
    {
        if (tenantId != Guid.Empty) _counts.AddOrUpdate(tenantId, 1, (_, count) => count + 1);
    }

    /// <summary>Publishes the pending batch, then what was counted since. Returns the number of events sent.</summary>
    public async Task<int> FlushAsync(CancellationToken cancellationToken)
    {
        await _flushing.WaitAsync(cancellationToken);
        try
        {
            if (_pending.Count == 0) _pending = Drain();
            var sent = 0;
            foreach (var usage in _pending)
            {
                await _sink.PublishAsync(usage, cancellationToken);
                sent++;
            }

            _pending = [];
            return sent;
        }
        catch (Exception exception) when (exception is not OperationCanceledException ||
                                          !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(exception, "API request usage could not be published; it is retried on the next pass");
            return 0;
        }
        finally
        {
            _flushing.Release();
        }
    }

    private List<ApiRequestUsageEvent> Drain()
    {
        var batch = new List<ApiRequestUsageEvent>();
        foreach (var tenantId in _counts.Keys)
            if (_counts.TryRemove(tenantId, out var count) && count > 0)
                batch.Add(new ApiRequestUsageEvent(tenantId, 0, 0, count, 0, Guid.NewGuid()));
        return batch;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_interval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
                await FlushAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        // Publishes what is left, for at most a few seconds so an unreachable broker does not hold the shutdown; a
        // second pass sends what was counted while the pending batch went out.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(FinalFlushTimeout);
        try
        {
            await FlushAsync(timeout.Token);
            await FlushAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            _logger.LogWarning("API request usage not published before shutdown; these counts are lost");
        }
    }
}

/// <summary>The <c>tenant-usage-events</c> payload (ADR-0009), PascalCase, with only <c>ApiRequests</c> set.</summary>
public sealed record ApiRequestUsageEvent(Guid TenantId, int EventsConsumed, int AlertsTriggered, long ApiRequests,
    int ChannelUsage, Guid EventId);

public interface IApiRequestUsageSink
{
    Task PublishAsync(ApiRequestUsageEvent usage, CancellationToken cancellationToken);
}

/// <summary>Publishes to <c>tenant-usage-events</c>, keyed by tenant like the other usage producers.</summary>
public sealed class KafkaApiRequestUsageSink : IApiRequestUsageSink, IDisposable
{
    private readonly IProducer<string, string> _producer;
    private readonly string _topic;

    public KafkaApiRequestUsageSink(string bootstrapServers, string topic)
    {
        _producer = new ProducerBuilder<string, string>(new ProducerConfig
        {
            BootstrapServers = bootstrapServers,
            Acks = Acks.All,
            EnableIdempotence = true,
            MessageTimeoutMs = 30000
        }).Build();
        _topic = topic;
    }

    public async Task PublishAsync(ApiRequestUsageEvent usage, CancellationToken cancellationToken)
    {
        var message = new Message<string, string>
        {
            Key = usage.TenantId.ToString(),
            Value = JsonSerializer.Serialize(usage),
            Headers = new Headers()
        };
        using var activity = KafkaTracing.StartPublish(_topic, message.Headers);
        await _producer.ProduceAsync(_topic, message, cancellationToken);
    }

    public void Dispose() => _producer.Dispose();
}
