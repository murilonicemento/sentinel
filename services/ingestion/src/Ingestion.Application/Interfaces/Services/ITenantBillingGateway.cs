namespace Ingestion.Application.Interfaces.Services;

public interface ITenantBillingGateway
{
    Task<bool> ValidateTenantAsync(Guid tenantId, CancellationToken cancellationToken = default);

    /// <summary>
    /// True when the tenant's events of the current billing period are at the plan's hard limit. An answer that
    /// cannot be obtained (tenants-billing unavailable, unknown tenant) is false: the quota is a billing rule and
    /// never stops the ingestion of a risk event on its own.
    /// </summary>
    Task<bool> IsEventQuotaExhaustedAsync(Guid tenantId, CancellationToken cancellationToken = default);
}
