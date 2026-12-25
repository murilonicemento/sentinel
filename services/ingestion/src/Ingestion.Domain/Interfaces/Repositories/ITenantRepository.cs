using Ingestion.Domain.AggregateRoots;

namespace Ingestion.Domain.Interfaces.Repositories;

public interface ITenantRepository
{
    public Task<bool> ExistsAsync(Guid tenantId);
    public Task<Tenant?> GetByIdAsync(Guid tenantId);

    /// <summary>
    /// Inserts the tenant unless a row with its id exists, and returns whether the stored row is active. Safe under
    /// concurrent registrations of the same tenant.
    /// </summary>
    public Task<bool> EnsureRegisteredAsync(Tenant tenant);
}