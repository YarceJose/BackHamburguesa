using Application.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Persistence;

/// <summary>
/// Transaction boundary backed by the scoped <see cref="AppDBContext"/>. Uses the retrying execution
/// strategy required by <c>EnableRetryOnFailure</c>, so the whole action (including the transaction)
/// is retried as a unit on transient PostgreSQL errors.
/// </summary>
public sealed class EfUnitOfWork(AppDBContext db) : IUnitOfWork
{
    public Task<T> ExecuteInTransactionAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken ct = default)
    {
        var strategy = db.Database.CreateExecutionStrategy();
        return strategy.ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var result = await action(ct);
            await tx.CommitAsync(ct);
            return result;
        });
    }

    public Task ExecuteInTransactionAsync(Func<CancellationToken, Task> action, CancellationToken ct = default) =>
        ExecuteInTransactionAsync(async token =>
        {
            await action(token);
            return true;
        }, ct);
}
