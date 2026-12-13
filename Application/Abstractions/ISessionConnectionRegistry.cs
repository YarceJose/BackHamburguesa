using Domain.Enums;

namespace Application.Abstractions;

/// <summary>
/// Closes the open real-time sockets of sessions that were just revoked, so a signed-out or demoted
/// user stops receiving updates immediately instead of only when the browser chooses to reconnect.
/// Implemented per instance by the API layer (application code must not know about SignalR).
/// </summary>
public interface ISessionConnectionRegistry
{
    void AbortSession(int userId, Guid sessionId);

    void AbortUser(int userId);

    void AbortRoles(IReadOnlyCollection<UserRole> roles);
}
