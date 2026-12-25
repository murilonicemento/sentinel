namespace Ingestion.Application.Interfaces.Services;

public interface ITenantBillingGateway
{
    Task<bool> ValidateTenantAsync(Guid tenantId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads the tenant from tenants-billing, the owner of tenants, to register it locally the first time ingestion
    /// sees it (ING-24). <see cref="TenantLookupStatus.Unavailable"/> covers any answer other than the tenant or 404.
    /// </summary>
    Task<TenantLookup> FindTenantAsync(Guid tenantId, CancellationToken cancellationToken = default);

    /// <summary>
    /// True when the tenant's events of the current billing period are at the plan's hard limit. An answer that
    /// cannot be obtained (tenants-billing unavailable, unknown tenant) is false: the quota is a billing rule and
    /// never stops the ingestion of a risk event on its own.
    /// </summary>
    Task<bool> IsEventQuotaExhaustedAsync(Guid tenantId, CancellationToken cancellationToken = default);
}


public enum TenantLookupStatus
{
    Found,
    NotFound,
    Unavailable
}

/// <summary>The tenant as tenants-billing answered it; <see cref="Name"/> is set only when it was found.</summary>
public sealed record TenantLookup(TenantLookupStatus Status, string? Name = null, bool IsActive = false)
{
    public static TenantLookup NotFound { get; } = new(TenantLookupStatus.NotFound);
    public static TenantLookup Unavailable { get; } = new(TenantLookupStatus.Unavailable);
}
