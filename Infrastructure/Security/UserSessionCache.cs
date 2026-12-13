using System.Collections.Concurrent;

namespace Infrastructure.Security;

/// <summary>
/// Singleton: session validity kept in memory for a minute so authenticated requests do not hit the
/// database every time. Revocations update the entry immediately on this instance; other replicas
/// (if any) pick the change up when the entry expires or the session id leaves the cache.
/// </summary>
public sealed class UserSessionCache(TimeProvider clock)
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(1);
    private readonly ConcurrentDictionary<Guid, Entry> _entries = new();

    public bool TryGet(Guid sessionId, out int userId, out bool active)
    {
        if (_entries.TryGetValue(sessionId, out var entry) && clock.GetUtcNow() - entry.LoadedAt < Lifetime)
        {
            userId = entry.UserId;
            active = entry.Active;
            return true;
        }

        userId = 0;
        active = false;
        return false;
    }

    public void Set(Guid sessionId, int userId, bool active) =>
        _entries[sessionId] = new Entry(userId, active, clock.GetUtcNow());

    public void MarkRevoked(Guid sessionId, int userId) =>
        _entries[sessionId] = new Entry(userId, false, clock.GetUtcNow());

    private readonly record struct Entry(int UserId, bool Active, DateTimeOffset LoadedAt);
}
