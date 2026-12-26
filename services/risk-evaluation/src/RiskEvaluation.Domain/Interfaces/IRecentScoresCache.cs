namespace RiskEvaluation.Domain.Interfaces;

/// <summary>Recent scores by exact position: a nearby point does not reuse another point's score (RE-18).</summary>
public interface IRecentScoresCache
{
    Task<RiskScoreCacheEntry?> GetAsync(double latitude, double longitude, CancellationToken cancellationToken = default);
    Task SetAsync(double latitude, double longitude, RiskScoreCacheEntry entry, TimeSpan? expiration = null, CancellationToken cancellationToken = default);

    /// <summary>Makes every cached score unreachable (a new generation); returns the new generation.</summary>
    Task<long> InvalidateAllAsync(CancellationToken cancellationToken = default);
}