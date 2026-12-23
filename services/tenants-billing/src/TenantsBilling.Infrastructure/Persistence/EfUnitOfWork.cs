using TenantsBilling.Application.Persistence;

namespace TenantsBilling.Infrastructure.Persistence;

/// <summary>
/// Runs the work in a database transaction and saves what it staged (the outbox messages) before committing
/// (ADR-0014). The repositories' own saves and conditional updates run in the same transaction. An exception rolls
/// everything back, and the staged messages are discarded with the scope.
/// </summary>
public sealed class EfUnitOfWork : IUnitOfWork
{
    private readonly TenantsBillingDbContext _context;

    public EfUnitOfWork(TenantsBillingDbContext context)
    {
        _context = context;
    }

    public async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work,
        CancellationToken cancellationToken = default)
    {
        if (_context.Database.CurrentTransaction is not null)
            return await work(cancellationToken);

        await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
        var result = await work(cancellationToken);
        await _context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }
}
