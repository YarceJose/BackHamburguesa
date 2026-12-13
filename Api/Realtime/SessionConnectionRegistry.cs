using System.Collections.Concurrent;
using Application.Abstractions;
using Domain.Enums;
using Microsoft.AspNetCore.SignalR;

namespace Api.Realtime;

/// <summary>
/// Remembers the SignalR connections open in THIS instance, keyed by user/session/role, so a
/// revocation can call <see cref="HubCallerContext.Abort"/> instead of waiting for a client to leave.
/// Multi-instance deployments abort their own sockets; the database remains the source of truth for
/// new connections, and the front also reacts to the "sessions revoked" event.
/// </summary>
public sealed class SessionConnectionRegistry : ISessionConnectionRegistry
{
    private sealed record Entry(HubCallerContext Context, int UserId, Guid SessionId, UserRole Role);

    private readonly ConcurrentDictionary<string, Entry> _entries = new();

    public void Register(HubCallerContext context, int userId, Guid sessionId, UserRole role) =>
        _entries[context.ConnectionId] = new Entry(context, userId, sessionId, role);

    public void Unregister(string connectionId) => _entries.TryRemove(connectionId, out _);

    public void AbortSession(int userId, Guid sessionId) =>
        AbortWhere(e => e.UserId == userId && e.SessionId == sessionId);

    public void AbortUser(int userId) => AbortWhere(e => e.UserId == userId);

    public void AbortRoles(IReadOnlyCollection<UserRole> roles) =>
        AbortWhere(e => roles.Contains(e.Role));

    private void AbortWhere(Func<Entry, bool> predicate)
    {
        foreach (var (connectionId, entry) in _entries)
        {
            if (!predicate(entry) || !_entries.TryRemove(connectionId, out _)) continue;
            entry.Context.Abort();
        }
    }
}
