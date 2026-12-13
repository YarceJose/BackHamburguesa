using Application.Abstractions;
using Domain.Entities;

namespace Application.Features.Users;

/// <summary>
/// Call after saving a user whose security stamp changed: revokes every stored session and tells their
/// open screens to sign out. The database is the source of truth for the stamp, so every instance sees it.
/// </summary>
public sealed class UserSessions(IUserSessionStore sessions, IOrderEvents events, ISessionConnectionRegistry connections)
{
    public async Task RevokeIfChangedAsync(User user, string previousStamp, CancellationToken ct)
    {
        if (user.SecurityStamp == previousStamp) return;
        await sessions.RevokeAllAsync(user.Id, ct);
        connections.AbortUser(user.Id);
        await events.UserSessionRevokedAsync(user.Id, ct);
    }

    /// <summary>
    /// Signs out every device except the one making the request (used after changing the own password).
    /// The stamp is not rotated, so the current token keeps working.
    /// </summary>
    public async Task RevokeOtherSessionsAsync(int userId, Guid currentSessionId, CancellationToken ct)
    {
        var revoked = await sessions.RevokeOthersAsync(userId, currentSessionId, ct);
        foreach (var sessionId in revoked)
        {
            connections.AbortSession(userId, sessionId);
            await events.SessionRevokedAsync(sessionId, ct);
        }
    }
}
