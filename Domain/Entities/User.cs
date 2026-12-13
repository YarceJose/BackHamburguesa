using Domain.Enums;
using Domain.Errors;
using System.Text.RegularExpressions;
using Domain.Exceptions;

namespace Domain.Entities;

public sealed partial class User
{
    private User() { }                       // required by EF Core

    public int Id { get; private set; }
    public string FullName { get; private set; } = null!;
    /// <summary>Sign-in name (admin, cook, delivery).</summary>
    public string? Username { get; private set; }
    public string? Email { get; private set; }
    public string? Phone { get; private set; }
    public string? PasswordHash { get; private set; }
    public UserRole Role { get; private set; }
    public bool IsActive { get; private set; } = true;
    public DateTime CreatedAt { get; private set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; private set; } = DateTime.UtcNow;
    public DateTime? LastLoginAt { get; private set; }
    public DateTime? DeletedAt { get; private set; }

    // ---------- Sign-in lockout (brute-force protection) ----------
    public const int MaxFailedLoginAttempts = 5;
    public static readonly TimeSpan FailedLoginWindow = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);

    public int FailedLoginCount { get; private set; }
    public DateTime? LastFailedLoginAt { get; private set; }
    public DateTime? LockoutUntil { get; private set; }

    /// <summary>
    /// Random value copied into every JWT. It changes when the user is deactivated, gets a new password
    /// or a new role, which invalidates all their open sessions at once.
    /// </summary>
    public string SecurityStamp { get; private set; } = NewStamp();

    /// <summary>Only active users with a password can sign in.</summary>
    public bool CanLogin => Role.IsStaff() && IsActive && PasswordHash is not null;

    /// <summary>Creates a staff user (admin, cook or delivery) who signs in with username and password.</summary>
    public static User CreateStaff(string fullName, string username, string? email, string? phone, string passwordHash, UserRole role)
    {
        if (!role.IsStaff())
            throw new DomainException(ErrorCodes.UserRoleNotStaff, "Only Admin, Cook and Delivery roles can have credentials.");
        if (string.IsNullOrWhiteSpace(passwordHash))
            throw new DomainException(ErrorCodes.UserPasswordRequired, "Password is required for staff.");

        return new User
        {
            FullName = NormalizeName(fullName),
            Username = NormalizeUsername(username),
            Email = string.IsNullOrWhiteSpace(email) ? null : NormalizeEmail(email),
            Phone = NormalizePhone(phone),
            PasswordHash = passwordHash,
            Role = role
        };
    }

    public void UpdateProfile(string fullName, string? username, string? email, string? phone)
    {
        FullName = NormalizeName(fullName);
        Username = NormalizeUsername(username);
        Email = string.IsNullOrWhiteSpace(email) ? null : NormalizeEmail(email);
        Phone = NormalizePhone(phone);
        Touch();
    }

    /// <summary>Changing the role signs the user out (their tokens carry the old role).</summary>
    public void ChangeRole(UserRole newRole)
    {
        if (newRole == Role) return;
        if (!newRole.IsStaff())
            throw new DomainException(ErrorCodes.UserRoleNotStaff, "Unknown role.");

        Role = newRole;
        RotateSecurityStamp();
        Touch();
    }

    /// <summary>
    /// Changes the password. By default it rotates the stamp and signs the user out everywhere;
    /// pass <paramref name="rotateStamp"/> = false when only the other devices must be signed out.
    /// </summary>
    public void ChangePassword(string newPasswordHash, bool rotateStamp = true)
    {
        PasswordHash = newPasswordHash;
        if (rotateStamp) RotateSecurityStamp();
        Touch();
    }

    public bool IsLockedOut(DateTime utcNow) => LockoutUntil is { } until && until > utcNow;

    /// <summary>A successful sign-in clears any failed-attempt counters.</summary>
    public void RegisterLogin(DateTime utcNow)
    {
        LastLoginAt = utcNow;
        ResetFailedLogins();
    }

    public void RegisterLogin() => RegisterLogin(DateTime.UtcNow);

    /// <summary>
    /// Counts a wrong password. Attempts outside the sliding window start a new count; when the
    /// threshold is reached the account is locked for <see cref="LockoutDuration"/>.
    /// </summary>
    public void RegisterFailedLogin(DateTime utcNow)
    {
        if (LastFailedLoginAt is null || utcNow - LastFailedLoginAt.Value > FailedLoginWindow)
            FailedLoginCount = 0;

        FailedLoginCount++;
        LastFailedLoginAt = utcNow;
        if (FailedLoginCount >= MaxFailedLoginAttempts)
            LockoutUntil = utcNow.Add(LockoutDuration);
    }

    public void ResetFailedLogins()
    {
        FailedLoginCount = 0;
        LastFailedLoginAt = null;
        LockoutUntil = null;
    }

    public void Deactivate()
    {
        if (!IsActive) return;
        IsActive = false;
        DeletedAt = DateTime.UtcNow;
        RotateSecurityStamp();
        Touch();
    }

    public void Activate()
    {
        if (IsActive) return;
        IsActive = true;
        DeletedAt = null;
        Touch();
    }

    /// <summary>Signs the user out everywhere (their current tokens stop working).</summary>
    public void RotateSecurityStamp() => SecurityStamp = NewStamp();

    private static string NewStamp() => Guid.NewGuid().ToString("N");

    public static string NormalizeEmail(string email) => email.Trim().ToLowerInvariant();

    /// <summary>3–30 characters: lowercase letters, digits, dot, dash or underscore.</summary>
    public static string NormalizeUsername(string? username)
    {
        if (string.IsNullOrWhiteSpace(username))
            throw new DomainException(ErrorCodes.UserUsernameRequired, "Username is required for staff.");
        var value = username.Trim().ToLowerInvariant();
        if (!UsernamePattern().IsMatch(value))
            throw new DomainException(ErrorCodes.UserUsernameInvalid, "Username must be 3-30 characters: letters, digits, dot, dash or underscore.");
        return value;
    }

    [GeneratedRegex("^[a-z0-9._-]{3,30}$")]
    private static partial Regex UsernamePattern();

    private static string NormalizeName(string fullName)
    {
        if (string.IsNullOrWhiteSpace(fullName))
            throw new DomainException(ErrorCodes.UserNameRequired, "Full name is required.");
        return fullName.Trim();
    }

    private static string? NormalizePhone(string? phone) =>
        string.IsNullOrWhiteSpace(phone) ? null : phone.Trim();

    private void Touch() => UpdatedAt = DateTime.UtcNow;
}
