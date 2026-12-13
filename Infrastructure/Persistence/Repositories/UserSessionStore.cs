using Application.Abstractions;
using Application.Exceptions;
using Domain.Enums;
using Domain.Errors;
using Domain.Interfaces;
using Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Persistence.Repositories;

/// <summary>
/// Database-backed session store. Sign-in and day-close take PostgreSQL advisory locks so the
/// concurrent-user limit and staff revocation are correct across any number of API instances.
/// </summary>
public sealed class UserSessionStore(
    AppDBContext db,
    IStoreSettingsRepository settingsRepo,
    IUnitOfWork unitOfWork,
    TimeProvider clock) : IUserSessionStore
{
    // Distinct, stable lock keys. Global serializes the session count; per-user serializes one user's
    // sign-ins/revocations. Always acquire global before per-user to avoid deadlocks.
    private const long GlobalSessionLock = 5_200_000_000L;
    private static long UserLock(int userId) => 5_300_000_000L + userId;

    public Task StartAsync(Guid sessionId, int userId, UserRole role, string? device, string? ip, DateTime expiresAt, CancellationToken ct) =>
        unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            await LockAsync(GlobalSessionLock, token);
            await LockAsync(UserLock(userId), token);

            var now = clock.GetUtcNow().UtcDateTime;
            var settings = await settingsRepo.GetAsync(token);

            // "Cerrar jornada" blocks kitchen and delivery; the admin can always sign in.
            if (role != UserRole.Admin && !settings.IsOpen)
                throw new BusinessRuleException(ErrorCodes.StoreClosed,
                    "The store is closed. Ask the administrator to open the day.");

            if (role != UserRole.Admin && settings.MaxConcurrentUsers > 0)
            {
                var alreadyActive = await db.UserSessions.AnyAsync(
                    s => s.UserId == userId && s.RevokedAt == null && s.ExpiresAt > now, token);

                if (!alreadyActive)
                {
                    // Distinct non-admin users with at least one live session; the same user counts once.
                    var activeUsers = await (
                        from s in db.UserSessions
                        join u in db.Users on s.UserId equals u.Id
                        where s.RevokedAt == null && s.ExpiresAt > now && u.Role != UserRole.Admin
                        select s.UserId).Distinct().CountAsync(token);

                    if (activeUsers >= settings.MaxConcurrentUsers)
                        throw new BusinessRuleException(ErrorCodes.SessionLimitReached,
                            "The store has reached its limit of simultaneous users. Try again later.");
                }
            }

            db.UserSessions.Add(UserSession.Start(sessionId, userId, device, ip, expiresAt, now));
            await db.SaveChangesAsync(token);
        }, ct);

    public async ValueTask<bool> IsActiveAsync(int userId, Guid sessionId, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var stored = await db.UserSessions.AsNoTracking()
            .Where(s => s.Id == sessionId && s.UserId == userId)
            .Select(s => new { s.RevokedAt, s.ExpiresAt })
            .FirstOrDefaultAsync(ct);

        return stored is not null && stored.RevokedAt is null && stored.ExpiresAt > now;
    }

    public Task RevokeAsync(int userId, Guid sessionId, CancellationToken ct) =>
        unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            await LockAsync(UserLock(userId), token);
            var now = clock.GetUtcNow().UtcDateTime;
            await db.UserSessions
                .Where(s => s.Id == sessionId && s.UserId == userId && s.RevokedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, (DateTime?)now), token);
        }, ct);

    public async Task<IReadOnlyList<Guid>> RevokeOthersAsync(int userId, Guid keepSessionId, CancellationToken ct) =>
        await unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            await LockAsync(UserLock(userId), token);
            var now = clock.GetUtcNow().UtcDateTime;
            var ids = await db.UserSessions.AsNoTracking()
                .Where(s => s.UserId == userId && s.Id != keepSessionId && s.RevokedAt == null && s.ExpiresAt > now)
                .Select(s => s.Id)
                .ToListAsync(token);

            if (ids.Count > 0)
                await db.UserSessions
                    .Where(s => ids.Contains(s.Id))
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, (DateTime?)now), token);

            return ids;
        }, ct);

    public Task RevokeAllAsync(int userId, CancellationToken ct) =>
        unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            await LockAsync(UserLock(userId), token);
            var now = clock.GetUtcNow().UtcDateTime;
            await db.UserSessions
                .Where(s => s.UserId == userId && s.RevokedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, (DateTime?)now), token);
        }, ct);

    public Task RevokeRolesAsync(IReadOnlyCollection<UserRole> roles, CancellationToken ct) =>
        unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            await LockAsync(GlobalSessionLock, token);
            var roleValues = roles.ToList();
            var now = clock.GetUtcNow().UtcDateTime;

            var sessions = await (
                from s in db.UserSessions
                join u in db.Users on s.UserId equals u.Id
                where s.RevokedAt == null && roleValues.Contains(u.Role)
                select s).ToListAsync(token);

            if (sessions.Count == 0) return;
            foreach (var session in sessions) session.Revoke(now);
            await db.SaveChangesAsync(token);
        }, ct);

    public Task<int> PurgeAsync(DateTime cutoff, CancellationToken ct) =>
        unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            await LockAsync(GlobalSessionLock, token);
            return await db.UserSessions
                .Where(s => s.ExpiresAt < cutoff || (s.RevokedAt != null && s.RevokedAt < cutoff))
                .ExecuteDeleteAsync(token);
        }, ct);

    private Task LockAsync(long key, CancellationToken ct) =>
        db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock({0})", key, ct);
}
