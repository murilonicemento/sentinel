using System.Text;
using Confluent.Kafka;

namespace Sentinel.Messaging.Reliability;

/// <summary>
/// Headers of a dead-letter replay addressed to one consumer group. A replay goes back to the original topic, which
/// other services may also read (the sensor topics are read by risk-evaluation and geospatial): every consumer that
/// runs <see cref="ReliableConsumerLoop"/> commits and skips a message addressed to another group, so only the
/// consumer that failed reprocesses it.
/// </summary>
public static class DeadLetterReplay
{
    /// <summary>Consumer group that must reprocess the message; other groups skip it.</summary>
    public const string TargetGroupHeader = "sentinel-replay-group";

    /// <summary>Position of the dead letter that was replayed (<c>{topic}:{partition}:{offset}</c>), for tracing.</summary>
    public const string SourceHeader = "sentinel-replay-of";

    /// <summary>The group the message is addressed to, or null when it is not a targeted replay.</summary>
    public static string? TargetGroup(Headers? headers) =>
        headers is not null && headers.TryGetLastBytes(TargetGroupHeader, out var value)
            ? Encoding.UTF8.GetString(value)
            : null;

    /// <summary>
    /// Headers of a failed message to keep in its dead letter: all but <see cref="TargetGroupHeader"/>, so a replay that
    /// fails again does not reach the dead-letter topic addressed to a group (a consumer of that topic would skip it).
    /// </summary>
    public static Headers HeadersForDeadLetter(Headers? original)
    {
        var headers = new Headers();
        if (original is null) return headers;
        foreach (var header in original)
            if (header.Key != TargetGroupHeader)
                headers.Add(header.Key, header.GetValueBytes());
        return headers;
    }

    /// <summary>True when the message is a replay addressed to a group other than <paramref name="consumerGroup"/>.</summary>
    public static bool IsAddressedToAnotherGroup(Headers? headers, string consumerGroup) =>
        TargetGroup(headers) is { } target && !string.Equals(target, consumerGroup, StringComparison.Ordinal);
}
