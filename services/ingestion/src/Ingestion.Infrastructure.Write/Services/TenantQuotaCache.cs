using System.Collections.Concurrent;

namespace Ingestion.Infrastructure.Write.Services;

/// <summary>
/// Remembers for a short time whether each tenant's event quota is exhausted, so a poll that brings many readings
/// asks tenants-billing once. Usage reaches tenants-billing asynchronously anyway, so the quota is already enforced
/// with some delay; the lifetime only adds to it. Process-local: each instance asks on its own.
/// </summary>
public sealed class TenantQuotaCache
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);

    private readonly ConcurrentDictionary<Guid, (bool Exhausted, DateTimeOffset ExpiresAt)> _entries = new();
    private readonly TimeProvider _clock;

    public TenantQuotaCache(TimeProvider clock)
    {
        _clock = clock;
    }

    public bool TryGet(Guid tenantId, out bool exhausted)
    {
        if (_entries.TryGetValue(tenantId, out var entry) && entry.ExpiresAt > _clock.GetUtcNow())
        {
            exhausted = entry.Exhausted;
            return true;
        }

        exhausted = false;
        return false;
    }

    public void Set(Guid tenantId, bool exhausted) =>
        _entries[tenantId] = (exhausted, _clock.GetUtcNow() + Lifetime);
}
