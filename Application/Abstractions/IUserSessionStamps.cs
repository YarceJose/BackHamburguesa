namespace Application.Abstractions;

/// <summary>
/// Current <c>User.SecurityStamp</c> per user, read from the database so every instance sees
/// a password/role change immediately (no in-memory cache to go stale).
/// </summary>
public interface IUserSessionStamps
{
    /// <summary>The current stamp, or null when the user does not exist.</summary>
    ValueTask<string?> GetAsync(int userId, CancellationToken ct);
}
