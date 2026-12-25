using System.Text.Json;

namespace Sentinel.DeadLetterReplay;

/// <summary>A dead letter read from a dead-letter topic, in the fields the replay needs.</summary>
internal sealed record DeadLetter(
    string OriginalTopic,
    int OriginalPartition,
    long OriginalOffset,
    string? Key,
    string Payload,
    string ErrorCode,
    DateTimeOffset? FailedAt,
    string? ConsumerGroup)
{
    /// <summary>
    /// Reads the <c>DeadLetterEnvelope</c> of <c>Sentinel.Messaging</c> (<c>OriginalTopic</c>, <c>Partition</c>,
    /// <c>Offset</c>, <c>Key</c>, <c>Payload</c>, <c>ErrorCode</c>, <c>FailedAt</c>, <c>ConsumerGroup</c>; used by
    /// risk-evaluation, alert-orchestrator, channels and audit-compliance) and the older format of
    /// <c>geospatial-dead-letter</c> (<c>OriginalPartition</c>, <c>OriginalOffset</c>, no key nor group). Returns null for
    /// anything else, such as <c>tenant-usage-events-dlq</c> and <c>reporting-events-dead-letter</c>, which their
    /// services already replay.
    /// </summary>
    public static DeadLetter? Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            var originalTopic = String(root, "OriginalTopic");
            var payload = String(root, "Payload");
            if (string.IsNullOrWhiteSpace(originalTopic) || payload is null) return null;

            return new DeadLetter(
                originalTopic,
                (int)(Number(root, "Partition") ?? Number(root, "OriginalPartition") ?? -1),
                Number(root, "Offset") ?? Number(root, "OriginalOffset") ?? -1,
                String(root, "Key"),
                payload,
                String(root, "ErrorCode") ?? "UNKNOWN",
                root.TryGetProperty("FailedAt", out var failedAt) && failedAt.ValueKind == JsonValueKind.String &&
                failedAt.TryGetDateTimeOffset(out var value)
                    ? value
                    : null,
                String(root, "ConsumerGroup") is { Length: > 0 } group ? group : null);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? String(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long? Number(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt64(out var number)
            ? number
            : null;
}
