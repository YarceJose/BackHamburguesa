using Domain.Entities;

namespace Domain.Ports;

public sealed record AccessToken(string Token, DateTime ExpiresAt);

/// <summary>Port that issues access tokens (implemented with JWT in Infrastructure).</summary>
public interface IToken
{
    /// <summary>
    /// Issues a token bound to one persisted session. Keep this overload as the only one used by login:
    /// the <paramref name="sessionId"/> lets the device be signed out individually.
    /// </summary>
    AccessToken GenerateToken(User user, Guid sessionId);

    /// <summary>Kept for source compatibility; tokens without a session id are rejected by the API.</summary>
    [Obsolete("Use GenerateToken(user, sessionId) so the session can be revoked per device.")]
    AccessToken GenerateToken(User user);
}
