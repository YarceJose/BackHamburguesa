using Application.Abstractions;
using Domain.Entities;

namespace Application.Features.Users;

/// <summary>
/// Call after saving a user whose security stamp changed: refreshes the cache (their tokens stop working
/// right away), revokes every stored session and tells their open screens to sign out.
/// </summary>
public sealed class UserSessions(IUserSessionStamps stamps, IUserSessionStore sessions, IOrderEvents events)
{
    public async Task RevokeIfChangedAsync(User user, string previousStamp, CancellationToken ct)
    {
        if (user.SecurityStamp == previousStamp) return;
        stamps.Set(user.Id, user.SecurityStamp);
        await sessions.RevokeAllAsync(user.Id, ct);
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
            await events.SessionRevokedAsync(sessionId, ct);
    }
}
