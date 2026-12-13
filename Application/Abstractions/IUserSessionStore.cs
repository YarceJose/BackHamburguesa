namespace Application.Abstractions;

/// <summary>
/// One persisted session per sign-in/device. The JWT carries the session id in the <c>sid</c> claim,
/// so a single device can be signed out without touching the user's other sessions.
/// </summary>
public interface IUserSessionStore
{
    /// <summary>Registers a new session. Called on every successful sign-in.</summary>
    Task StartAsync(Guid sessionId, int userId, string? device, string? ip, DateTime expiresAt, CancellationToken ct);

    /// <summary>True while the session exists for that user, was not revoked and has not expired.</summary>
    ValueTask<bool> IsActiveAsync(int userId, Guid sessionId, CancellationToken ct);

    /// <summary>Signs out one device.</summary>
    Task RevokeAsync(int userId, Guid sessionId, CancellationToken ct);

    /// <summary>Signs out every device except <paramref name="keepSessionId"/>; returns the revoked ids.</summary>
    Task<IReadOnlyList<Guid>> RevokeOthersAsync(int userId, Guid keepSessionId, CancellationToken ct);

    /// <summary>Signs out every device of the user (password reset, deactivation, role change).</summary>
    Task RevokeAllAsync(int userId, CancellationToken ct);
}
