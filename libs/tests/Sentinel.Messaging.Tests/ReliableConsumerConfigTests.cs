using Confluent.Kafka;
using Sentinel.Messaging.Reliability;
using Xunit;

namespace Sentinel.Messaging.Tests;

public class ReliableConsumerConfigTests
{
    [Fact]
    public void CreateConfig_CommitsManuallyAndRereadsMetadataEvery30Seconds()
    {
        var config = ReliableConsumerLoop.CreateConfig("kafka:9092", "geospatial-service-consumer");

        Assert.Equal("kafka:9092", config.BootstrapServers);
        Assert.Equal("geospatial-service-consumer", config.GroupId);
        Assert.Equal(AutoOffsetReset.Earliest, config.AutoOffsetReset);
        Assert.False(config.EnableAutoCommit);
        Assert.False(config.EnableAutoOffsetStore);
        // librdkafka's default (5 min) left a consumer that subscribed before its topics existed out of the group
        // for minutes after the compose stack started.
        Assert.Equal(30_000, config.TopicMetadataRefreshIntervalMs);
    }
}
