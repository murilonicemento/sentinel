namespace Geospatial.Infrastructure.Options;

public sealed class KafkaConsumerOptions
{
    /// <summary>
    /// Topics carrying <c>SensorEventDetected</c>: ingestion's <c>disaster-event-detected</c> and
    /// <c>climatic-event-detected</c> (X-24). The single <c>TopicName</c> (<c>sensor-event-detected</c>) was removed
    /// after its sunset (ADR-0012).
    /// </summary>
    public string[] Topics { get; init; } = [];

    public string DeadLetterTopic { get; init; } = default!;
}
