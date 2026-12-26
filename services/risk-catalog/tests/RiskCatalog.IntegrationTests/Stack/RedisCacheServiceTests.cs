using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using RiskCatalog.Infrastructure.Cache;
using StackExchange.Redis;

namespace RiskCatalog.IntegrationTests.Stack;

public sealed class RedisCacheFixture : IAsyncLifetime
{
    private readonly PlatformRedis _redis = new();

    public IConnectionMultiplexer Service { get; private set; } = null!;
    public IConnectionMultiplexer Admin { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        await _redis.StartAsync();
        Service = await ConnectionMultiplexer.ConnectAsync(_redis.ConnectionString);
        Admin = await ConnectionMultiplexer.ConnectAsync(_redis.AdminConnectionString);
    }

    public async Task DisposeAsync()
    {
        await Service.DisposeAsync();
        await Admin.DisposeAsync();
        await _redis.DisposeAsync();
    }
}

/// <summary>The cache as the risk-catalog Redis user: invalidation by prefix generation, without SCAN.</summary>
public sealed class RedisCacheServiceTests(RedisCacheFixture fixture) : IClassFixture<RedisCacheFixture>
{
    private sealed record Entry(string Value);

    private RedisCacheService Cache() =>
        new(fixture.Service, NullLogger<RedisCacheService>.Instance, new ConfigurationBuilder().Build());

    private static string Code() => "T" + Guid.NewGuid().ToString("N")[..8];

    [Fact]
    public async Task APatternInvalidatesTheKeysUnderItsPrefix_AndNothingElse()
    {
        var cache = Cache();
        var code = Code();
        await cache.SetAsync($"risk-matrix:{code}:3:0", new Entry("a"));
        await cache.SetAsync($"risk-matrix:{code}:4:0", new Entry("b"));
        await cache.SetAsync($"idf-curve:{code}:10", new Entry("c"));

        await cache.RemoveByPatternAsync($"risk-matrix:{code}:3:*");

        Assert.Null(await cache.GetAsync<Entry>($"risk-matrix:{code}:3:0"));
        Assert.Equal("b", (await cache.GetAsync<Entry>($"risk-matrix:{code}:4:0"))?.Value);

        await cache.RemoveByPatternAsync("risk-matrix:*");

        Assert.Null(await cache.GetAsync<Entry>($"risk-matrix:{code}:4:0"));
        Assert.Equal("c", (await cache.GetAsync<Entry>($"idf-curve:{code}:10"))?.Value);
    }

    [Fact]
    public async Task AfterInvalidation_ANewValueIsReadInsteadOfTheOldOne()
    {
        var cache = Cache();
        var key = $"event-types:{Code()}";
        await cache.SetAsync(key, new Entry("old"));

        await cache.RemoveByPatternAsync("event-types:*");
        await cache.SetAsync(key, new Entry("new"));

        Assert.Equal("new", (await cache.GetAsync<Entry>(key))?.Value);
        Assert.True(await cache.ExistsAsync(key));
        await cache.RemoveAsync(key);
        Assert.False(await cache.ExistsAsync(key));
    }

    [Fact]
    public async Task EveryStoredKey_IsUnderTheServicePrefix()
    {
        var cache = Cache();
        var code = Code();
        await cache.SetAsync($"severity-criterion:{code}:1", new Entry("x"));
        await cache.RemoveByPatternAsync($"severity-criterion:{code}:*");

        var server = fixture.Admin.GetServer(fixture.Admin.GetEndPoints()[0]);
        var keys = new List<string>();
        await foreach (var key in server.KeysAsync(pattern: $"*{code}*")) keys.Add(key!);

        Assert.NotEmpty(keys);
        Assert.All(keys, key => Assert.StartsWith("risk-catalog:", key));
    }

    [Fact]
    public async Task OnlyPrefixPatternsAreAccepted()
    {
        var cache = Cache();

        await Assert.ThrowsAnyAsync<Exception>(() => cache.RemoveByPatternAsync("risk-matrix:*:3:*"));
    }
}
