using System.Text;
using Confluent.Kafka;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Sentinel.Messaging.Reliability;
using Xunit;

namespace Sentinel.Messaging.Tests;

/// <summary>
/// A dead-letter replay goes back to a topic other services may also read: only the consumer group it is addressed
/// to reprocesses it, and every other group commits it without processing.
/// </summary>
public sealed class DeadLetterReplayTests
{
    private const string Group = "risk-evaluation-group";

    [Theory]
    [InlineData(null, true)]
    [InlineData(Group, true)]
    [InlineData("geospatial-service-consumer", false)]
    public async Task TheLoop_ProcessesOnlyMessagesThatAreNotAReplayForAnotherGroup(string? targetGroup,
        bool expectedHandled)
    {
        var headers = new Headers();
        if (targetGroup is not null)
            headers.Add(DeadLetterReplay.TargetGroupHeader, Encoding.UTF8.GetBytes(targetGroup));
        var message = new ConsumeResult<string?, string>
        {
            Topic = "climatic-event-detected",
            Partition = new Partition(0),
            Offset = new Offset(7),
            Message = new Message<string?, string> { Value = "{}", Headers = headers }
        };

        using var stopping = new CancellationTokenSource();
        var consumer = new Mock<IConsumer<string?, string>>();
        consumer.SetupSequence(c => c.Consume(It.IsAny<TimeSpan>()))
            .Returns(message)
            .Returns(() =>
            {
                stopping.Cancel();
                return null!;
            });
        var handled = false;

        await ReliableConsumerLoop.RunAsync(consumer.Object, ["climatic-event-detected"], Processor(),
            (_, _) =>
            {
                handled = true;
                return Task.FromResult(MessageHandlingResult.Processed);
            },
            new ConsumerReliabilityOptions(), NullLogger.Instance, stopping.Token);

        Assert.Equal(expectedHandled, handled);
        consumer.Verify(c => c.Commit(message), Times.Once);
    }

    [Fact]
    public void TheLastTargetGroupHeaderWins()
    {
        // A dead letter keeps the headers of the message that failed, which may itself have been a replay.
        var headers = new Headers
        {
            { DeadLetterReplay.TargetGroupHeader, Encoding.UTF8.GetBytes("old-group") },
            { DeadLetterReplay.TargetGroupHeader, Encoding.UTF8.GetBytes(Group) }
        };

        Assert.Equal(Group, DeadLetterReplay.TargetGroup(headers));
        Assert.False(DeadLetterReplay.IsAddressedToAnotherGroup(headers, Group));
        Assert.True(DeadLetterReplay.IsAddressedToAnotherGroup(headers, "old-group"));
    }

    [Fact]
    public void ADeadLetter_KeepsTheOriginalHeadersButNotTheReplayTarget()
    {
        var original = new Headers
        {
            { "traceparent", Encoding.UTF8.GetBytes("00-trace-span-01") },
            { DeadLetterReplay.TargetGroupHeader, Encoding.UTF8.GetBytes(Group) },
            { DeadLetterReplay.SourceHeader, Encoding.UTF8.GetBytes("risk-evaluation-dead-letter:0:4") }
        };

        var headers = DeadLetterReplay.HeadersForDeadLetter(original);

        Assert.Null(DeadLetterReplay.TargetGroup(headers));
        Assert.Equal(["traceparent", DeadLetterReplay.SourceHeader], headers.Select(h => h.Key));
        Assert.Empty(DeadLetterReplay.HeadersForDeadLetter(null));
    }

    private static ReliableMessageProcessor Processor() =>
        new(new Mock<IDeadLetterSink>().Object, Group, new ConsumerReliabilityOptions(), _ => false,
            NullLogger.Instance);
}
