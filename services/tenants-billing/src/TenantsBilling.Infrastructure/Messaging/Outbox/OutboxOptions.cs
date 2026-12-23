namespace TenantsBilling.Infrastructure.Messaging.Outbox;

/// <summary>Relay settings, read from the <c>Outbox</c> section (ADR-0014).</summary>
public sealed class OutboxOptions
{
    /// <summary>Pause between relay passes when nothing is pending.</summary>
    public TimeSpan Interval { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Messages locked and sent per transaction.</summary>
    public int BatchSize { get; init; } = 50;

    /// <summary>How long sent messages are kept before they are deleted.</summary>
    public TimeSpan Retention { get; init; } = TimeSpan.FromDays(7);
}
