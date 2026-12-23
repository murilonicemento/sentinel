using Confluent.Kafka;
using TenantsBilling.Domain.Events;
using Sentinel.Messaging;

namespace TenantsBilling.Infrastructure.Messaging;

public sealed class KafkaTenantEventPublisher : ITenantEventPublisher
{
    private readonly IProducer<Null, string> _producer;
    private readonly string _topic;

    public KafkaTenantEventPublisher(IProducer<Null, string> producer, string topic)
    {
        _producer = producer;
        _topic = topic;
    }

    public async Task PublishAsync(string eventType, object payload, CancellationToken cancellationToken = default)
    {
        var json = Serialize(eventType, payload);
        var kafkaMessage = new Message<Null, string> { Value = json, Headers = new Headers() };
        using var activity = KafkaTracing.StartPublish(_topic, kafkaMessage.Headers);
        await _producer.ProduceAsync(_topic, kafkaMessage, cancellationToken);
    }

    /// <summary>The <c>tenants-billing-events</c> envelope, shared with the outbox publisher.</summary>
    public static string Serialize(string eventType, object payload) =>
        System.Text.Json.JsonSerializer.Serialize(new
        {
            eventType,
            occurredAt = DateTime.UtcNow,
            payload
        });
}
