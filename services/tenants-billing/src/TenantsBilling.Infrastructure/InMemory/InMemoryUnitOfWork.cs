using TenantsBilling.Application.Persistence;

namespace TenantsBilling.Infrastructure.InMemory;

/// <summary>Without PostgreSQL there is no transaction: the work runs and the ports publish directly.</summary>
public sealed class InMemoryUnitOfWork : IUnitOfWork
{
    public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken = default)
        => work(cancellationToken);
}
