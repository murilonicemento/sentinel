using AlertOrchestrator.Infrastructure.Persistence;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;

namespace AlertOrchestrator.UnitTests.Configuration;

/// <summary>
/// Every signal comes from risk-updated, tagged as a sensor reading, so a default rule that asked for a satellite or
/// for distinct sources could never trigger (X-24).
/// </summary>
public class DefaultTriggerRulesTests
{
    [Theory]
    [InlineData("flood")]
    [InlineData("wildfire")]
    [InlineData("earthquake")]
    [InlineData("landslide")]
    [InlineData("storm")]
    [InlineData("heatwave")]
    [InlineData("rainfall")]
    [InlineData("windgust")]
    [InlineData("pressurechange")]
    [InlineData("temperatureanomaly")]
    [InlineData("humidityanomaly")]
    public async Task DefaultRule_CanBeMetByRiskSignalsAlone(string riskType)
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var port = new InMemoryConfigurationPort(cache, NullLogger<InMemoryConfigurationPort>.Instance);

        var rule = await port.GetConfigurationAsync(riskType, "tenant-1");

        Assert.Equal(1, rule.RequiredDistinctSources);
        Assert.False(rule.RequireSatellite);
    }

    /// <summary>
    /// The event types ingestion publishes (lower-cased by risk-evaluation) have their own rule, and the High floor
    /// of the risk-evaluation score (0.75, RE-20) reaches each of them (AO-15).
    /// </summary>
    [Theory]
    [InlineData("rainfall", 0.65)]
    [InlineData("windgust", 0.65)]
    [InlineData("pressurechange", 0.65)]
    [InlineData("temperatureanomaly", 0.7)]
    [InlineData("humidityanomaly", 0.7)]
    [InlineData("flood", 0.7)]
    [InlineData("earthquake", 0.6)]
    [InlineData("landslide", 0.75)]
    public async Task IngestionEventTypes_HaveTheirOwnRuleReachedByAHighScore(string riskType, double threshold)
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var port = new InMemoryConfigurationPort(cache, NullLogger<InMemoryConfigurationPort>.Instance);

        var rule = await port.GetConfigurationAsync(riskType, "tenant-1");

        Assert.Equal(threshold, rule.Threshold);
        Assert.True(0.75 >= rule.Threshold);
    }
}
