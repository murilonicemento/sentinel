using System.Text.Json;
using TenantsBilling.Application.Auditing;
using TenantsBilling.Domain.Events;

namespace TenantsBilling.Infrastructure.Messaging.Outbox;

// With PostgreSQL, the publishing ports stage messages in the outbox instead of sending them (ADR-0014). Payloads
// and keys match the direct Kafka publishers.

public sealed class OutboxTenantEventPublisher(OutboxWriter outbox, string topic) : ITenantEventPublisher
{
    public Task PublishAsync(string eventType, object payload, CancellationToken cancellationToken = default)
    {
        outbox.Stage(topic, key: null, KafkaTenantEventPublisher.Serialize(eventType, payload));
        return Task.CompletedTask;
    }
}

public sealed class OutboxAuditEventPublisher(OutboxWriter outbox, string topic) : IAuditEventPublisher
{
    public Task PublishAsync(AuditEventEnvelope auditEvent, CancellationToken cancellationToken = default)
    {
        outbox.Stage(topic, auditEvent.TenantId, JsonSerializer.Serialize(auditEvent));
        return Task.CompletedTask;
    }
}
