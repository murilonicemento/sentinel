using Geospatial.Api.Options;
using Geospatial.Infrastructure.Options;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Geospatial.IntegrationTests;

public class GeospatialOptionsValidationTests
{
    private static readonly Dictionary<string, string?> Valid = new()
    {
        ["Elasticsearch:Url"] = "http://elasticsearch:9200",
        ["KafkaConsumerOptions:Topics:0"] = "disaster-event-detected",
        ["KafkaConsumerOptions:Topics:1"] = "climatic-event-detected",
        ["KafkaConsumerOptions:DeadLetterTopic"] = "geospatial-dead-letter"
    };

    private static ServiceProvider Provider(string key, string? value)
    {
        var settings = new Dictionary<string, string?>(Valid) { [key] = value };
        return new ServiceCollection()
            .AddGeospatialOptions(new ConfigurationBuilder().AddInMemoryCollection(settings).Build())
            .BuildServiceProvider();
    }

    [Fact]
    public void ValidSettings_Bind()
    {
        using var provider = Provider("Elasticsearch:Url", "http://elasticsearch:9200");

        Assert.Equal(["disaster-event-detected", "climatic-event-detected"],
            provider.GetRequiredService<IOptions<KafkaConsumerOptions>>().Value.Topics);
    }

    [Fact]
    public void RemovedTopicName_WithoutTopics_FailsStartup()
    {
        var settings = new Dictionary<string, string?>
        {
            ["Elasticsearch:Url"] = "http://elasticsearch:9200",
            ["KafkaConsumerOptions:TopicName"] = "sensor-event-detected",
            ["KafkaConsumerOptions:DeadLetterTopic"] = "geospatial-dead-letter"
        };
        using var provider = new ServiceCollection()
            .AddGeospatialOptions(new ConfigurationBuilder().AddInMemoryCollection(settings).Build())
            .BuildServiceProvider();

        var exception = Assert.Throws<OptionsValidationException>(() =>
            provider.GetRequiredService<IStartupValidator>().Validate());
        Assert.Contains("KafkaConsumerOptions:Topics", exception.Message);
    }

    [Theory]
    [InlineData("Elasticsearch:Url", "not-a-url")]
    [InlineData("KafkaConsumerOptions:Topics:0", "")]
    [InlineData("KafkaConsumerOptions:DeadLetterTopic", "")]
    public void InvalidSettings_FailWithTheKeyName(string key, string value)
    {
        using var provider = Provider(key, value);

        var exception = Assert.Throws<OptionsValidationException>(() =>
            provider.GetRequiredService<IStartupValidator>().Validate());
        Assert.Contains(key.EndsWith(":0", StringComparison.Ordinal) ? key[..^2] : key, exception.Message);
    }
}
