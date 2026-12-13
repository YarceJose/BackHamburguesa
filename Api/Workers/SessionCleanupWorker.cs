using Application.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Workers;

/// <summary>
/// Deletes sessions that expired or were revoked more than a week ago, so the table does not grow forever.
/// Runs once at startup and then every six hours; safe across replicas (the store serializes the delete).
/// </summary>
public sealed class SessionCleanupWorker(IServiceScopeFactory scopes, ILogger<SessionCleanupWorker> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(6);
    private static readonly TimeSpan Retention = TimeSpan.FromDays(7);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                using var scope = scopes.CreateScope();
                var store = scope.ServiceProvider.GetRequiredService<IUserSessionStore>();
                var clock = scope.ServiceProvider.GetRequiredService<TimeProvider>();
                var cutoff = clock.GetUtcNow().UtcDateTime - Retention;
                var removed = await store.PurgeAsync(cutoff, stoppingToken);
                if (removed > 0) logger.LogInformation("Purged {Count} old session(s)", removed);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Session cleanup failed; retrying on the next tick");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
