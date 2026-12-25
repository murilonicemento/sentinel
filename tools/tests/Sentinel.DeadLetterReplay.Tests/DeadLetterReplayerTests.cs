using System.Text.Json;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Sentinel.Messaging.Reliability;
using Testcontainers.Kafka;
using Xunit;

namespace Sentinel.DeadLetterReplay.Tests;

/// <summary>Reads a real dead-letter topic and republishes to the original topic.</summary>
public sealed class DeadLetterReplayerTests : IAsyncLifetime
{
    private const string DeadLetterTopic = "risk-evaluation-dead-letter";
    private const string OriginalTopic = "climatic-event-detected";
    private readonly KafkaContainer _kafka = new KafkaBuilder("confluentinc/cp-kafka:7.6.0").Build();

    public async Task InitializeAsync()
    {
        await _kafka.StartAsync();
        using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = Servers }).Build();
        await admin.CreateTopicsAsync([
            new TopicSpecification { Name = DeadLetterTopic, NumPartitions = 2, ReplicationFactor = 1 },
            new TopicSpecification { Name = OriginalTopic, NumPartitions = 1, ReplicationFactor = 1 }
        ]);

        using var producer = new ProducerBuilder<string?, string>(new ProducerConfig { BootstrapServers = Servers })
            .Build();
        foreach (var (partition, eventId, code) in new[]
                 {
                     (0, "e-1", "UNEXPECTED_PROCESSING_ERROR"), (1, "e-2", "INVALID_PAYLOAD"),
                     (1, "e-3", "UNEXPECTED_PROCESSING_ERROR")
                 })
            await producer.ProduceAsync(new TopicPartition(DeadLetterTopic, partition), new Message<string?, string>
            {
                Value = JsonSerializer.Serialize(new DeadLetterEnvelope
                {
                    OriginalTopic = OriginalTopic,
                    Key = $"key-{eventId}",
                    Payload = $$"""{"EventId":"{{eventId}}"}""",
                    ErrorCode = code,
                    ErrorReason = "Processing failed",
                    FailedAt = DateTimeOffset.UtcNow,
                    ConsumerGroup = "risk-evaluation-group"
                })
            });
        await producer.ProduceAsync(new TopicPartition(DeadLetterTopic, 0),
            new Message<string?, string> { Value = "not an envelope" });
    }

    public Task DisposeAsync() => _kafka.DisposeAsync().AsTask();

    private string Servers => _kafka.GetBootstrapAddress();

    private ReplayOptions Options(bool execute) => new()
    {
        BootstrapServers = Servers,
        DeadLetterTopic = DeadLetterTopic,
        ErrorCodes = new HashSet<string> { "UNEXPECTED_PROCESSING_ERROR" },
        Execute = execute
    };

    [Fact]
    public async Task ADryRun_PublishesNothing_AndExecuteReplaysTheSelectedDeadLetters()
    {
        var output = new StringWriter();

        var dryRun = await new DeadLetterReplayer(Options(execute: false), output).RunAsync(default);

        Assert.Equal(new ReplaySummary(Read: 4, Matched: 3, Replayed: 2, Skipped: 1), dryRun);
        Assert.Empty(ReadOriginalTopic());
        Assert.DoesNotContain("EventId", output.ToString());

        var executed = await new DeadLetterReplayer(Options(execute: true), new StringWriter()).RunAsync(default);

        Assert.Equal(2, executed.Replayed);
        var replayed = ReadOriginalTopic().OrderBy(m => m.Key).ToList();
        Assert.Equal(["key-e-1", "key-e-3"], replayed.Select(m => m.Key));
        Assert.Equal("""{"EventId":"e-1"}""", replayed[0].Value);
        Assert.All(replayed, m => Assert.Equal("risk-evaluation-group",
            Messaging.Reliability.DeadLetterReplay.TargetGroup(m.Headers)));
    }

    private List<Message<string?, string>> ReadOriginalTopic()
    {
        using var consumer = new ConsumerBuilder<string?, string>(new ConsumerConfig
        {
            BootstrapServers = Servers,
            GroupId = $"check-{Guid.NewGuid():N}",
            AutoOffsetReset = AutoOffsetReset.Earliest
        }).Build();
        var end = consumer.QueryWatermarkOffsets(new TopicPartition(OriginalTopic, 0), TimeSpan.FromSeconds(10)).High;
        var messages = new List<Message<string?, string>>();
        if (end.Value == 0) return messages;
        consumer.Assign(new TopicPartitionOffset(OriginalTopic, 0, Offset.Beginning));
        while (messages.Count < end.Value && consumer.Consume(TimeSpan.FromSeconds(10)) is { } result)
            messages.Add(result.Message);
        return messages;
    }
}
