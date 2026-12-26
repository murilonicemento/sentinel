using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using RiskCatalog.Application.Interfaces;
using StackExchange.Redis;

namespace RiskCatalog.Infrastructure.Cache;

/// <summary>
/// The read cache in Redis. Keys keep their logical form (<c>risk-matrix:FLOOD:3:0</c>) for the Application and are
/// stored under <c>risk-catalog:cache:v2:</c>, stamped with the generation of every prefix of the key
/// (<c>risk-matrix:</c>, <c>risk-matrix:FLOOD:</c>, ...). <see cref="RemoveByPatternAsync"/> bumps the generation of
/// the pattern's prefix, which makes every key under it unreachable at once; the old entries expire by their TTL. No
/// command lists the keyspace: the service's Redis user may not run SCAN or KEYS (platform/init-db/redis/start.sh).
/// </summary>
public class RedisCacheService : ICacheService
{
    private const string CacheNamespace = "risk-catalog:cache:v2:";
    private const string GenerationNamespace = "risk-catalog:generation:";

    private readonly IDatabase _database;
    private readonly IConnectionMultiplexer _connectionMultiplexer;
    private readonly ILogger<RedisCacheService> _logger;
    private readonly JsonSerializerOptions _jsonOptions;

    public RedisCacheService(
        IConnectionMultiplexer connectionMultiplexer,
        ILogger<RedisCacheService> logger,
        IConfiguration configuration)
    {
        _connectionMultiplexer = connectionMultiplexer;
        _database = connectionMultiplexer.GetDatabase();
        _logger = logger;
        _jsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        RegisterCallbacks();
    }

    public async Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default) where T : class
    {
        try
        {
            var cachedValue = await _database.StringGetAsync(await StoredKeyAsync(key));

            if (!cachedValue.HasValue)
            {
                _logger.LogDebug("Cache miss for key: {key}", key);

                return null;
            }

            _logger.LogDebug("Cache hit for key: {key}", key);

            return JsonSerializer.Deserialize<T>(cachedValue!, _jsonOptions);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to get value from cache for key: {key}", key);

            return null;
        }
    }

    public async Task SetAsync<T>(string key, T value, TimeSpan? expiration = null,
        CancellationToken cancellationToken = default) where T : class
    {
        try
        {
            var serializedValue = JsonSerializer.Serialize(value, _jsonOptions);
            var defaultExpiration = expiration ?? TimeSpan.FromHours(1);

            await _database.StringSetAsync(await StoredKeyAsync(key), serializedValue, defaultExpiration);

            _logger.LogDebug(
                "Value cached successfully. Key: {key}, Expiration: {expiration}",
                key,
                defaultExpiration);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to set value in cache for key: {key}", key);
        }
    }

    public async Task RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        try
        {
            await _database.KeyDeleteAsync(await StoredKeyAsync(key));

            _logger.LogDebug("Key removed from cache: {key}", key);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to remove key from cache: {key}", key);
        }
    }

    public async Task RemoveByPatternAsync(string pattern, CancellationToken cancellationToken = default)
    {
        try
        {
            var generation = await _database.StringIncrementAsync(GenerationNamespace + PatternPrefix(pattern));

            _logger.LogDebug("Cache entries under {pattern} invalidated (generation {generation})", pattern,
                generation);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to remove keys by pattern from cache: {pattern}", pattern);
            throw new Exception("An error ocurred.", ex);
        }
    }

    public async Task<bool> ExistsAsync(string key, CancellationToken cancellationToken = default)
    {
        try
        {
            return await _database.KeyExistsAsync(await StoredKeyAsync(key));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to check if key exists in cache: {key}", key);
            return false;
        }
    }

    /// <summary>The prefixes of a key, at each ':' (<c>a:</c>, <c>a:b:</c> for <c>a:b:c</c>).</summary>
    private static IReadOnlyList<string> Prefixes(string key)
    {
        var prefixes = new List<string>();
        for (var index = key.IndexOf(':'); index >= 0; index = key.IndexOf(':', index + 1))
            prefixes.Add(key[..(index + 1)]);
        return prefixes;
    }

    /// <summary>The prefix a pattern invalidates: only "&lt;prefix&gt;:*" patterns are supported.</summary>
    private static string PatternPrefix(string pattern)
    {
        var prefix = pattern.EndsWith(":*", StringComparison.Ordinal) ? pattern[..^1] : null;
        if (prefix is null || prefix.IndexOfAny(['*', '?', '[']) >= 0)
            throw new ArgumentException($"Cache pattern '{pattern}' is not '<prefix>:*'.", nameof(pattern));
        return prefix;
    }

    private async Task<RedisKey> StoredKeyAsync(string key)
    {
        var prefixes = Prefixes(key);
        if (prefixes.Count == 0) return CacheNamespace + "-:" + key;

        var generations = await _database.StringGetAsync(
            prefixes.Select(prefix => (RedisKey)(GenerationNamespace + prefix)).ToArray());
        var stamp = string.Join('.', generations.Select(generation => generation.IsNull ? "0" : generation.ToString()));
        return CacheNamespace + stamp + ":" + key;
    }

    private void RegisterCallbacks()
    {
        _connectionMultiplexer.ConnectionFailed += (sender, e) =>
        {
            _logger.LogError(
                "Redis connection failed. EndPoint: {endPoint}, FailureType: {failureType}",
                e.EndPoint,
                e.FailureType);
        };
        _connectionMultiplexer.ConnectionRestored += (sender, e) =>
        {
            _logger.LogInformation(
                "Redis connection restored. EndPoint: {endPoint}",
                e.EndPoint);
        };
        _connectionMultiplexer.ErrorMessage += (sender, e) =>
        {
            _logger.LogError(
                "Redis error message. EndPoint: {endPoint}, Message: {message}",
                e.EndPoint,
                e.Message);
        };
    }
}
