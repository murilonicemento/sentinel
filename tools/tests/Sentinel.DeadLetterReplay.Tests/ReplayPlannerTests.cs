using System.Text;
using System.Text.Json;
using Confluent.Kafka;
using Sentinel.Messaging.Reliability;
using Xunit;

namespace Sentinel.DeadLetterReplay.Tests;

public sealed class ReplayPlannerTests
{
    private static readonly TopicPartitionOffset Position = new("risk-evaluation-dead-letter", 0, 4);

    private static string Envelope(string errorCode = "UNEXPECTED_PROCESSING_ERROR",
        string group = "risk-evaluation-group", string topic = "climatic-event-detected",
        DateTimeOffset? failedAt = null) => JsonSerializer.Serialize(new DeadLetterEnvelope
        {
            OriginalTopic = topic,
            Partition = 2,
            Offset = 41,
            Key = "tenant:sp-capital",
            Payload = """{"EventId":"e-1"}""",
            ErrorCode = errorCode,
            ErrorReason = "Processing failed",
            FailedAt = failedAt ?? new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.Zero),
            ConsumerGroup = group
        });

    private static ReplayOptions Options(Func<ReplayOptions, ReplayOptions>? configure = null)
    {
        var options = new ReplayOptions { BootstrapServers = "kafka:9092", DeadLetterTopic = Position.Topic };
        return configure is null ? options : configure(options);
    }

    [Fact]
    public void TheLibraryEnvelope_IsReplayedToItsTopicForItsGroup()
    {
        var decision = ReplayPlanner.Decide(Envelope(), Position, Options());

        Assert.NotNull(decision);
        Assert.True(decision.Replays);
        Assert.Equal("climatic-event-detected", decision.TargetTopic);
        Assert.Equal("risk-evaluation-group", decision.Group);
        Assert.Equal(new DeadLetter("climatic-event-detected", 2, 41, "tenant:sp-capital", """{"EventId":"e-1"}""",
            "UNEXPECTED_PROCESSING_ERROR", new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.Zero),
            "risk-evaluation-group"), decision.DeadLetter);
    }

    [Fact]
    public void TheGeospatialFormat_NeedsTheGroupFromTheCommandLine()
    {
        const string legacy = """
            {"OriginalTopic":"disaster-event-detected","OriginalPartition":1,"OriginalOffset":9,
             "Payload":"{}","FailedAt":"2026-12-25T12:00:00Z","ErrorCode":"INVALID_PAYLOAD","ErrorReason":"bad"}
            """;

        var withoutGroup = ReplayPlanner.Decide(legacy, Position, Options());
        var withGroup = ReplayPlanner.Decide(legacy, Position,
            Options(o => o with { Group = "geospatial-service-consumer" }));

        Assert.False(withoutGroup!.Replays);
        Assert.Contains("--group", withoutGroup.SkipReason);
        Assert.True(withGroup!.Replays);
        Assert.Equal("geospatial-service-consumer", withGroup.Group);
        Assert.Equal((1, 9L), (withGroup.DeadLetter!.OriginalPartition, withGroup.DeadLetter.OriginalOffset));
    }

    [Theory]
    [InlineData("""{"sourceTopic":"tenant-usage-events","originalPayload":"{}","reason":"x","attempts":3}""")]
    [InlineData("not json")]
    [InlineData("[]")]
    public void AnotherFormat_IsSkippedWithAReason(string value)
    {
        var decision = ReplayPlanner.Decide(value, Position, Options());

        Assert.False(decision!.Replays);
        Assert.Null(decision.DeadLetter);
    }

    [Fact]
    public void Filters_LeaveOutTheDeadLettersThatDoNotMatch()
    {
        var failedAt = new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);

        Assert.Null(ReplayPlanner.Decide(Envelope(errorCode: "INVALID_PAYLOAD"), Position,
            Options(o => o with { ErrorCodes = new HashSet<string> { "UNEXPECTED_PROCESSING_ERROR" } })));
        Assert.Null(ReplayPlanner.Decide(Envelope(), Position, Options(o => o with { Group = "other-group" })));
        Assert.Null(ReplayPlanner.Decide(Envelope(), Position, Options(o => o with { OriginalTopic = "risk-updated" })));
        Assert.Null(ReplayPlanner.Decide(Envelope(failedAt: failedAt), Position,
            Options(o => o with { FailedFrom = failedAt.AddSeconds(1) })));
        Assert.Null(ReplayPlanner.Decide(Envelope(failedAt: failedAt), Position,
            Options(o => o with { FailedUntil = failedAt })));
        Assert.Null(ReplayPlanner.Decide(Envelope(), Position, Options(o => o with { Partition = 1 })));
        Assert.Null(ReplayPlanner.Decide(Envelope(), Position, Options(o => o with { Partition = 0, FromOffset = 5 })));
        Assert.Null(ReplayPlanner.Decide(Envelope(), Position, Options(o => o with { Partition = 0, UntilOffset = 4 })));
        Assert.NotNull(ReplayPlanner.Decide(Envelope(), Position,
            Options(o => o with { Partition = 0, FromOffset = 4, UntilOffset = 5, FailedFrom = failedAt })));
    }

    [Fact]
    public void TheTargetTopic_ReplacesTheOriginalOne()
    {
        var decision = ReplayPlanner.Decide(Envelope(topic: "audit-events", group: "audit-compliance-group"),
            Position, Options(o => o with { TargetTopic = "audit-events-replay" }));

        Assert.Equal("audit-events-replay", decision!.TargetTopic);
    }

    [Fact]
    public void TheMessage_KeepsKeyAndPayloadAndIsAddressedToTheGroup()
    {
        var deadLetter = ReplayPlanner.Decide(Envelope(), Position, Options())!.DeadLetter!;

        var message = ReplayPlanner.CreateMessage(deadLetter, "risk-evaluation-group", Position);

        Assert.Equal("tenant:sp-capital", message.Key);
        Assert.Equal("""{"EventId":"e-1"}""", message.Value);
        Assert.Equal("risk-evaluation-group", Messaging.Reliability.DeadLetterReplay.TargetGroup(message.Headers));
        Assert.False(Messaging.Reliability.DeadLetterReplay.IsAddressedToAnotherGroup(message.Headers,
            "risk-evaluation-group"));
        Assert.True(Messaging.Reliability.DeadLetterReplay.IsAddressedToAnotherGroup(message.Headers,
            "geospatial-service-consumer"));
        Assert.True(message.Headers.TryGetLastBytes(Messaging.Reliability.DeadLetterReplay.SourceHeader,
            out var source));
        Assert.Equal("risk-evaluation-dead-letter:0:4", Encoding.UTF8.GetString(source));
    }
}
