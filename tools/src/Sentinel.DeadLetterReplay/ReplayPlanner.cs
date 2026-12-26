using System.Text;
using Confluent.Kafka;
using Sentinel.Messaging.Reliability;

namespace Sentinel.DeadLetterReplay;

/// <summary>What to do with one dead letter: replay it, or skip it with a reason.</summary>
internal sealed record ReplayDecision(DeadLetter? DeadLetter, string? TargetTopic, string? Group, string? SkipReason)
{
    public bool Replays => SkipReason is null;
}

internal static class ReplayPlanner
{
    /// <summary>
    /// Applies the filters to a dead letter read at <paramref name="position"/>. A dead letter that does not match a
    /// filter is skipped without a reason (it is not reported); one that matches but cannot be replayed is skipped with
    /// a reason.
    /// </summary>
    public static ReplayDecision? Decide(string value, TopicPartitionOffset position, ReplayOptions options)
    {
        if (options.Partition is { } partition && position.Partition.Value != partition) return null;
        if (options.FromOffset is { } from && position.Offset.Value < from) return null;
        if (options.UntilOffset is { } until && position.Offset.Value >= until) return null;

        var deadLetter = DeadLetter.Parse(value);
        if (deadLetter is null)
            return new ReplayDecision(null, null, null,
                "not a dead-letter envelope this tool reads (tenant-usage and reporting replay their own)");

        if (options.OriginalTopic is { } originalTopic &&
            !string.Equals(deadLetter.OriginalTopic, originalTopic, StringComparison.Ordinal)) return null;
        if (options.ErrorCodes.Count > 0 && !options.ErrorCodes.Contains(deadLetter.ErrorCode)) return null;
        if (options.FailedFrom is { } failedFrom && !(deadLetter.FailedAt >= failedFrom)) return null;
        if (options.FailedUntil is { } failedUntil && !(deadLetter.FailedAt < failedUntil)) return null;
        if (options.Group is { } wanted && deadLetter.ConsumerGroup is { } recorded &&
            !string.Equals(recorded, wanted, StringComparison.Ordinal)) return null;

        var group = deadLetter.ConsumerGroup ?? options.Group;
        if (group is null)
            return new ReplayDecision(deadLetter, null, null, "the dead letter records no consumer group; pass --group");

        return new ReplayDecision(deadLetter, options.TargetTopic ?? deadLetter.OriginalTopic, group, null);
    }

    /// <summary>
    /// The replayed message: the original key and payload, addressed to <paramref name="group"/>, so the other
    /// consumers of the topic commit it without processing (<see cref="Sentinel.Messaging.Reliability.DeadLetterReplay"/>).
    /// </summary>
    public static Message<string?, string> CreateMessage(DeadLetter deadLetter, string group,
        TopicPartitionOffset position) => new()
        {
            Key = deadLetter.Key,
            Value = deadLetter.Payload,
            Headers = new Headers
            {
                { Messaging.Reliability.DeadLetterReplay.TargetGroupHeader, Encoding.UTF8.GetBytes(group) },
                {
                    Messaging.Reliability.DeadLetterReplay.SourceHeader,
                    Encoding.UTF8.GetBytes($"{position.Topic}:{position.Partition.Value}:{position.Offset.Value}")
                }
            }
        };
}
