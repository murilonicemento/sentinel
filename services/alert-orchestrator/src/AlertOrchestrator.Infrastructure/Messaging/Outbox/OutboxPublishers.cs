using AlertOrchestrator.Application.Events;
using AlertOrchestrator.Application.Interfaces.Messaging;
using Sentinel.Auditing;

namespace AlertOrchestrator.Infrastructure.Messaging.Outbox;

// With PostgreSQL, the publishing ports stage messages in the outbox instead of sending them (ADR-0014). The keys
// match the direct Kafka publishers: a random key for events and commands, the tenant for usage, reporting and audit
// (the event id for an audit event without tenant).

public sealed class OutboxEventPublisher(OutboxWriter outbox, string topic) : IEventPublisher
{
    public Task PublishAsync<T>(T @event, CancellationToken cancellationToken = default) where T : class
    {
        outbox.Stage(topic, Guid.NewGuid().ToString(), @event);
        return Task.CompletedTask;
    }
}

public sealed class OutboxCommandPublisher(OutboxWriter outbox, string topic) : ICommandPublisher
{
    public Task PublishAsync<T>(T command, CancellationToken cancellationToken = default) where T : class
    {
        outbox.Stage(topic, Guid.NewGuid().ToString(), command);
        return Task.CompletedTask;
    }
}

public sealed class OutboxTenantUsagePublisher(OutboxWriter outbox, string topic) : ITenantUsagePublisher
{
    public Task PublishAsync(TenantUsageEvent usage, CancellationToken cancellationToken = default)
    {
        outbox.Stage(topic, usage.TenantId.ToString(), usage);
        return Task.CompletedTask;
    }
}

public sealed class OutboxReportingEventPublisher(OutboxWriter outbox, string topic) : IReportingEventPublisher
{
    public Task PublishAsync(ReportingEventEnvelope reportingEvent, CancellationToken cancellationToken = default)
    {
        outbox.Stage(topic, reportingEvent.TenantId, reportingEvent);
        return Task.CompletedTask;
    }
}

public sealed class OutboxAuditEventPublisher(OutboxWriter outbox, string topic) : IAuditEventPublisher
{
    public Task PublishAsync(AuditEventEnvelope auditEvent, CancellationToken cancellationToken = default)
    {
        outbox.Stage(topic, auditEvent.TenantId ?? auditEvent.EventId, auditEvent);
        return Task.CompletedTask;
    }
}
