using System.Diagnostics;
using TenantsBilling.Infrastructure.Persistence;
using Confluent.Kafka;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Sentinel.Messaging;

namespace TenantsBilling.Infrastructure.Messaging.Outbox;

/// <summary>
/// Sends pending outbox messages to Kafka (ADR-0014). Each pass locks a batch (<c>FOR UPDATE SKIP LOCKED</c>), so a
/// second instance skips it, sends the messages in order and marks the sent ones in the same transaction. A message
/// whose send fails stays pending for the next pass. A crash between the send and the commit sends it again:
/// audit-compliance deduplicates <c>audit-events</c> by <c>SourceService</c> and <c>EventId</c>, and
/// <c>tenants-billing-events</c> has no internal consumer (ADR-0012).
/// </summary>
public sealed class OutboxRelayHostedService : BackgroundService
{
    private static readonly ActivitySource Source = new(KafkaTracing.ActivitySourceName);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IOutboxTransport _transport;
    private readonly TimeSpan _interval;
    private readonly int _batchSize;
    private readonly TimeSpan _retention;
    private readonly ILogger<OutboxRelayHostedService> _logger;

    public OutboxRelayHostedService(IServiceScopeFactory scopeFactory, IOutboxTransport transport,
        TimeSpan interval, int batchSize, TimeSpan retention, ILogger<OutboxRelayHostedService> logger)
    {
        _scopeFactory = scopeFactory;
        _transport = transport;
        _interval = interval;
        _batchSize = batchSize;
        _retention = retention;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // Drain while full batches are sent; a failed send ends the pass, so a broker outage is not hammered.
                while (await RelayBatchAsync(stoppingToken) == _batchSize)
                {
                }

                await DeleteSentAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                // The database or the broker is unavailable: keep the host up and try again on the next pass.
                _logger.LogError(exception, "Outbox relay pass failed; retrying in {Interval}", _interval);
            }

            await Task.Delay(_interval, stoppingToken);
        }
    }

    /// <summary>Sends one batch and returns how many of its messages were sent.</summary>
    public async Task<int> RelayBatchAsync(CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<TenantsBillingDbContext>();
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);

        var batch = await context.OutboxMessages
            .FromSql($"""
                SELECT * FROM outbox_messages
                WHERE processed_at IS NULL
                ORDER BY created_at, id
                LIMIT {_batchSize}
                FOR UPDATE SKIP LOCKED
                """)
            .ToListAsync(cancellationToken);

        var sent = 0;
        foreach (var message in batch)
        {
            using var relay = StartRelayActivity(message);
            try
            {
                await _transport.SendAsync(message, cancellationToken);
                message.ProcessedAt = DateTime.UtcNow;
                sent++;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                relay?.SetStatus(ActivityStatusCode.Error, "Send failed");
                _logger.LogError(exception, "Outbox message {OutboxId} to {Topic} not sent; it stays pending",
                    message.Id, message.Topic);
                // Later messages wait for the next pass, so the order of the batch is kept.
                break;
            }
        }

        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return sent;
    }

    private async Task DeleteSentAsync(CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<TenantsBillingDbContext>();
        var cutoff = DateTime.UtcNow - _retention;
        await context.OutboxMessages
            .Where(m => m.ProcessedAt != null && m.ProcessedAt < cutoff)
            .ExecuteDeleteAsync(cancellationToken);
    }

    /// <summary>Continues the trace of the operation that wrote the message, when it was recorded.</summary>
    private static Activity? StartRelayActivity(OutboxMessage message)
    {
        ActivityContext.TryParse(message.TraceParent, null, isRemote: true, out var parent);
        var activity = Source.StartActivity("outbox relay", ActivityKind.Internal, parent);
        activity?.SetTag("messaging.destination.name", message.Topic);
        activity?.SetTag("outbox.id", message.Id.ToString());
        return activity;
    }
}

/// <summary>Sends one outbox message; the Kafka implementation is <see cref="KafkaOutboxTransport"/>.</summary>
public interface IOutboxTransport
{
    Task SendAsync(OutboxMessage message, CancellationToken cancellationToken);
}

public sealed class KafkaOutboxTransport : IOutboxTransport, IDisposable
{
    private readonly IProducer<string?, string> _producer;

    public KafkaOutboxTransport(string bootstrapServers)
    {
        _producer = new ProducerBuilder<string?, string>(new ProducerConfig
        {
            BootstrapServers = bootstrapServers,
            Acks = Acks.All,
            EnableIdempotence = true
        }.WithSentinelSecurity()).BuildRecoverable();
    }

    public async Task SendAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        var kafkaMessage = new Message<string?, string>
        {
            Key = message.Key,
            Value = message.Payload,
            Headers = new Headers()
        };

        using var activity = KafkaTracing.StartPublish(message.Topic, kafkaMessage.Headers);
        await _producer.ProduceAsync(message.Topic, kafkaMessage, cancellationToken);
    }

    public void Dispose() => _producer.Dispose();
}
