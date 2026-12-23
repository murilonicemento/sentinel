namespace AlertOrchestrator.Infrastructure.Messaging.Outbox;

/// <summary>
/// A Kafka message written in the same transaction as the alert window that produced it and sent later by
/// <see cref="OutboxRelayHostedService"/> (ADR-0014).
/// </summary>
public sealed class OutboxMessage
{
    public Guid Id { get; init; }
    public string Topic { get; init; } = string.Empty;
    public string Key { get; init; } = string.Empty;
    public string Payload { get; init; } = string.Empty;

    /// <summary>W3C traceparent of the operation that wrote the message, so the relay continues its trace.</summary>
    public string? TraceParent { get; init; }

    public DateTime CreatedAt { get; init; }
    public DateTime? ProcessedAt { get; set; }
}
