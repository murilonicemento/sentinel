using System.Diagnostics.Metrics;

namespace Sentinel.Messaging.Reliability;

/// <summary>
/// Consumer outcomes (meter <see cref="MeterName"/>, exported by the Api): every consumed message ends processed,
/// dead-lettered, not durable (retries exhausted or dead-letter unavailable: the consumer seeks back and pauses) or
/// skipped as a dead-letter replay addressed to another consumer group.
/// Labels are the topic and outcome only.
/// </summary>
public static class MessagingMetrics
{
    public const string MeterName = "Sentinel.Messaging";

    private static readonly Meter Meter = new(MeterName);

    private static readonly Counter<long> Handled = Meter.CreateCounter<long>("sentinel_messages_handled",
        description: "Consumed messages per topic and outcome (processed, dead_lettered, not_durable, skipped_replay)");

    private static readonly Counter<long> Retries = Meter.CreateCounter<long>("sentinel_message_retries",
        description: "Retries after transient failures per topic");

    public static void Processed(string topic) => Handled.Add(1, new("topic", topic), new("outcome", "processed"));

    public static void DeadLettered(string topic) =>
        Handled.Add(1, new("topic", topic), new("outcome", "dead_lettered"));

    public static void NotDurable(string topic) => Handled.Add(1, new("topic", topic), new("outcome", "not_durable"));

    public static void SkippedReplay(string topic) =>
        Handled.Add(1, new("topic", topic), new("outcome", "skipped_replay"));

    public static void Retried(string topic) => Retries.Add(1, new KeyValuePair<string, object?>("topic", topic));

    private static readonly Counter<long> ProducersRebuilt = Meter.CreateCounter<long>("sentinel_kafka_producers_rebuilt",
        description: "Producers rebuilt after a fatal error (RecoverableProducer)");

    public static void ProducerRebuilt() => ProducersRebuilt.Add(1);
}
