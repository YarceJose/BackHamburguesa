namespace Infrastructure.Persistence.Entities;

/// <summary>
/// One sign-in from one device. The JWT carries <see cref="Id"/> in its <c>sid</c> claim so this row
/// can be revoked on its own without invalidating the user's other sessions.
/// Lives in Infrastructure (not Domain) to keep the domain model unchanged.
/// </summary>
public sealed class UserSession
{
    private UserSession() { } // required by EF Core

    public Guid Id { get; private set; }
    public int UserId { get; private set; }
    public string? Device { get; private set; }
    public string? Ip { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime LastSeenAt { get; private set; }
    public DateTime ExpiresAt { get; private set; }
    public DateTime? RevokedAt { get; private set; }

    public static UserSession Start(
        Guid id, int userId, string? device, string? ip, DateTime expiresAt, DateTime now) =>
        new()
        {
            Id = id,
            UserId = userId,
            Device = Truncate(device, 200),
            Ip = Truncate(ip, 64),
            CreatedAt = now,
            LastSeenAt = now,
            ExpiresAt = expiresAt
        };

    public bool IsActive(DateTime now) => RevokedAt is null && ExpiresAt > now;

    public void Revoke(DateTime now) => RevokedAt ??= now;

    private static string? Truncate(string? value, int maxLength) =>
        string.IsNullOrWhiteSpace(value) ? null
        : value.Length <= maxLength ? value
        : value[..maxLength];
}
