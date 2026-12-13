using Domain.Enums;

namespace Application.Abstractions;

/// <summary>
/// One persisted session per sign-in/device. The JWT carries the session id in the <c>sid</c> claim,
/// so a single device can be signed out without touching the user's other sessions.
/// </summary>
public interface IUserSessionStore
{
    /// <summary>
    /// Registers a new session and enforces the store's concurrent-user limit atomically.
    /// Throws <c>store.closed</c> when the day is closed (non-admin) and <c>auth.session_limit_reached</c>
    /// when the global staff-user limit is full. The same user counts once across all their devices;
    /// admins are always allowed.
    /// </summary>
    Task StartAsync(Guid sessionId, int userId, UserRole role, string? device, string? ip, DateTime expiresAt, CancellationToken ct);

    /// <summary>True while the session exists for that user, was not revoked and has not expired.</summary>
    ValueTask<bool> IsActiveAsync(int userId, Guid sessionId, CancellationToken ct);

    /// <summary>Signs out one device.</summary>
    Task RevokeAsync(int userId, Guid sessionId, CancellationToken ct);

    /// <summary>Signs out every device except <paramref name="keepSessionId"/>; returns the revoked ids.</summary>
    Task<IReadOnlyList<Guid>> RevokeOthersAsync(int userId, Guid keepSessionId, CancellationToken ct);

    /// <summary>Signs out every device of the user (password reset, deactivation, role change).</summary>
    Task RevokeAllAsync(int userId, CancellationToken ct);

    /// <summary>
    /// Signs out every session of the given roles ("Cerrar jornada" revokes Cook and Delivery while
    /// keeping Admin). Serialized with sign-ins so no concurrent login slips through after the cutoff.
    /// </summary>
    Task RevokeRolesAsync(IReadOnlyCollection<UserRole> roles, CancellationToken ct);

    /// <summary>Deletes sessions that expired or were revoked before <paramref name="cutoff"/>; returns how many.</summary>
    Task<int> PurgeAsync(DateTime cutoff, CancellationToken ct);
}
