using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using RiskEvaluation.Domain.Interfaces;
using RiskEvaluation.Domain.ValueObjects;
using StackExchange.Redis;

namespace RiskEvaluation.Infrastructure.Caching;

public class RedisRecentScoresCache : IRecentScoresCache
{
    private const string KeyPrefix = "risk:score:";

    // Bumped by InvalidateAllAsync. Every score key carries the generation it was written in, so a new catalog version
    // makes the older scores unreachable at once (they expire within DefaultExpiration) without listing the keyspace:
    // the service's Redis user may not run SCAN (platform/init-db/redis/start.sh).
    private const string GenerationKey = KeyPrefix + "generation";

    private readonly IDatabase _redis;
    private readonly ILogger<RedisRecentScoresCache> _logger;
    private static readonly TimeSpan DefaultExpiration = TimeSpan.FromMinutes(5);

    public RedisRecentScoresCache(IConnectionMultiplexer redis, ILogger<RedisRecentScoresCache> logger)
    {
        _redis = redis.GetDatabase();
        _logger = logger;
    }

    public async Task<RiskScoreCacheEntry?> GetAsync(double latitude, double longitude, CancellationToken cancellationToken = default)
    {
        var key = await BuildKeyAsync(latitude, longitude);
        var value = await _redis.StringGetAsync(key);

        if (value.IsNullOrEmpty)
        {
            return null;
        }

        try
        {
            var entry = JsonSerializer.Deserialize<RiskScoreCacheEntry>(value!);
            return entry;
        }
        catch (JsonException ex)
        {
            _logger.LogError(ex, "Failed to deserialize cache entry for {Latitude},{Longitude}", latitude, longitude);
            return null;
        }
    }

    public async Task SetAsync(double latitude, double longitude, RiskScoreCacheEntry entry, TimeSpan? expiration = null, CancellationToken cancellationToken = default)
    {
        var key = await BuildKeyAsync(latitude, longitude);
        var value = JsonSerializer.Serialize(entry);
        var expiry = expiration ?? DefaultExpiration;

        await _redis.StringSetAsync(key, value, expiry);
    }

    public Task<long> InvalidateAllAsync(CancellationToken cancellationToken = default) =>
        _redis.StringIncrementAsync(GenerationKey);

    // v3: exact position under the current generation. The v2 keys (no generation) and the v1 keys (whole degree) are
    // no longer read and expire within DefaultExpiration.
    private async Task<string> BuildKeyAsync(double latitude, double longitude)
    {
        var generation = await _redis.StringGetAsync(GenerationKey);
        return string.Create(CultureInfo.InvariantCulture,
            $"{KeyPrefix}v3:{(generation.IsNull ? "0" : generation.ToString())}:{latitude:R}:{longitude:R}");
    }
}
