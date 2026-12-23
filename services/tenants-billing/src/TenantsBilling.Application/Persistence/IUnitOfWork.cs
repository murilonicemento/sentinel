namespace TenantsBilling.Application.Persistence;

/// <summary>
/// Runs a change and the messages it publishes as one unit (ADR-0014). With PostgreSQL the work runs in a database
/// transaction and the publishing ports only stage outbox messages, so the state and its messages commit together or
/// not at all; an exception rolls both back. Without PostgreSQL the work just runs.
/// </summary>
public interface IUnitOfWork
{
    Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken = default);
}
