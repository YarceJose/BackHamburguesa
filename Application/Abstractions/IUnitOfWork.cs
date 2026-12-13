namespace Application.Abstractions;

/// <summary>
/// Runs a unit of work inside a single database transaction.
/// The configured retrying execution strategy wraps it, so a transient PostgreSQL failure
/// never leaves a half-applied change and the whole delegate is retried as one unit.
/// </summary>
public interface IUnitOfWork
{
    Task<T> ExecuteInTransactionAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken ct = default);
    Task ExecuteInTransactionAsync(Func<CancellationToken, Task> action, CancellationToken ct = default);
}
