using Application.Abstractions;
using Application.DTOs.Auth;
using Application.DTOs.Users;
using Application.Exceptions;
using Application.Features.Users;
using Application.Mediator;
using Domain.Entities;
using Domain.Interfaces;
using Domain.Ports;
using Domain.Errors;

namespace Application.Features.Auth;

// ---------- Login: admin, cook and delivery with username + password; customers never sign in ----------
public sealed record LoginCommand(LoginRequest Data, string? Device = null, string? Ip = null) : IRequest<LoginResponse>;

public sealed class LoginHandler(
    IUserRepository users, IPasswordHasher hasher, IToken tokens, IUserSessionStore sessions, TimeProvider clock)
    : IRequestHandler<LoginCommand, LoginResponse>
{
    public async Task<LoginResponse> Handle(LoginCommand cmd, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var username = cmd.Data.Username.Trim().ToLowerInvariant();
        var user = await users.GetByUsernameAsync(username, ct);

        // Same error for "not found", "customer", "inactive" or "wrong password": no information leaks.
        if (user is null || !user.CanLogin)
            throw new InvalidCredentialsException();

        if (user.IsLockedOut(now))
            throw new BusinessRuleException(ErrorCodes.AuthLockedOut, "Too many failed attempts. Try again later.");

        if (!hasher.Verify(cmd.Data.Password, user.PasswordHash!))
        {
            user.RegisterFailedLogin(now);
            await users.SaveChangesAsync(ct);
            throw new InvalidCredentialsException();
        }

        user.RegisterLogin(now);
        await users.SaveChangesAsync(ct);

        // A new sign-in creates its own session and never invalidates the user's other devices.
        var sessionId = Guid.NewGuid();
        var token = tokens.GenerateToken(user, sessionId);
        await sessions.StartAsync(sessionId, user.Id, user.Role, cmd.Device, cmd.Ip, token.ExpiresAt, ct);

        return new LoginResponse(token.Token, token.ExpiresAt, UserResponse.From(user));
    }
}

// ---------- Current user profile ----------
public sealed record GetProfileQuery(int UserId) : IRequest<UserResponse>;

public sealed class GetProfileHandler(UserGuard guard) : IRequestHandler<GetProfileQuery, UserResponse>
{
    public async Task<UserResponse> Handle(GetProfileQuery q, CancellationToken ct) =>
        UserResponse.From(await guard.FindAsync(q.UserId, ct));
}

// ---------- Change own password ----------
public sealed record ChangeOwnPasswordCommand(int UserId, Guid SessionId, ChangePasswordRequest Data) : IRequest;

public sealed class ChangeOwnPasswordHandler(IUserRepository users, IPasswordHasher hasher, UserGuard guard, UserSessions sessions)
    : IRequestHandler<ChangeOwnPasswordCommand, Unit>
{
    public async Task<Unit> Handle(ChangeOwnPasswordCommand cmd, CancellationToken ct)
    {
        var user = await guard.FindAsync(cmd.UserId, ct);

        if (!user.CanLogin || !hasher.Verify(cmd.Data.CurrentPassword, user.PasswordHash!))
            throw new BusinessRuleException(ErrorCodes.WrongCurrentPassword, "The current password is incorrect.");

        // Keep this device signed in: do not rotate the stamp, revoke the other sessions instead.
        user.ChangePassword(hasher.Hash(cmd.Data.NewPassword), rotateStamp: false);
        await users.SaveChangesAsync(ct);
        await sessions.RevokeOtherSessionsAsync(user.Id, cmd.SessionId, ct);
        return Unit.Value;
    }
}

// ---------- Logout: one device ----------
public sealed record LogoutCommand(int UserId, Guid SessionId) : IRequest;

public sealed class LogoutHandler(
    IUserSessionStore sessions, IOrderEvents events, ISessionConnectionRegistry connections)
    : IRequestHandler<LogoutCommand, Unit>
{
    public async Task<Unit> Handle(LogoutCommand cmd, CancellationToken ct)
    {
        await sessions.RevokeAsync(cmd.UserId, cmd.SessionId, ct);
        connections.AbortSession(cmd.UserId, cmd.SessionId);
        await events.SessionRevokedAsync(cmd.SessionId, ct);
        return Unit.Value;
    }
}

// ---------- Logout: every device ----------
public sealed record LogoutAllCommand(int UserId) : IRequest;

public sealed class LogoutAllHandler(UserGuard guard, IUserRepository users, UserSessions sessions)
    : IRequestHandler<LogoutAllCommand, Unit>
{
    public async Task<Unit> Handle(LogoutAllCommand cmd, CancellationToken ct)
    {
        var user = await guard.FindAsync(cmd.UserId, ct);
        var stamp = user.SecurityStamp;
        user.RotateSecurityStamp();
        await users.SaveChangesAsync(ct);
        await sessions.RevokeIfChangedAsync(user, stamp, ct); // every device signs out, this one too
        return Unit.Value;
    }
}
