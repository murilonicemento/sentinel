using System.Text.Json;
using Confluent.Kafka;
using Sentinel.Messaging;

namespace Sentinel.Auditing;

/// <summary>
/// Publishes <c>audit-events</c> in the v1 envelope, keyed by tenant (no key for platform actions), with the W3C
/// trace context in the headers.
/// </summary>
public sealed class KafkaAuditEventPublisher : IAuditEventPublisher, IDisposable
{
    private readonly IProducer<string?, string> _producer;
    private readonly string _topic;

    public KafkaAuditEventPublisher(string bootstrapServers, string topic)
    {
        _producer = new ProducerBuilder<string?, string>(new ProducerConfig
        {
            BootstrapServers = bootstrapServers,
            Acks = Acks.All,
            EnableIdempotence = true,
            // A request waits for the broker's acknowledgement; without Kafka it fails within this bound instead of
            // librdkafka's five-minute default.
            MessageTimeoutMs = 10_000
        }.WithSentinelSecurity()).BuildRecoverable();
        _topic = topic;
    }

    public async Task PublishAsync(AuditEventEnvelope auditEvent, CancellationToken cancellationToken = default)
    {
        var message = new Message<string?, string>
        {
            Key = auditEvent.TenantId,
            Value = AuditEventSerializer.Serialize(auditEvent),
            Headers = new Headers()
        };
        using var activity = KafkaTracing.StartPublish(_topic, message.Headers);
        await _producer.ProduceAsync(_topic, message, cancellationToken);
    }

    public void Dispose() => _producer.Dispose();
}

/// <summary>The JSON of an envelope, for the Kafka publisher and for services that stage it in an outbox.</summary>
public static class AuditEventSerializer
{
    public static string Serialize(AuditEventEnvelope auditEvent) => JsonSerializer.Serialize(auditEvent);
}
