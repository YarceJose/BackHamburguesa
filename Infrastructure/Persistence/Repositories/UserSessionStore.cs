using Application.Abstractions;
using Infrastructure.Persistence.Entities;
using Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Persistence.Repositories;

public sealed class UserSessionStore(AppDBContext db, UserSessionCache cache, TimeProvider clock) : IUserSessionStore
{
    public async Task StartAsync(Guid sessionId, int userId, string? device, string? ip, DateTime expiresAt, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        db.UserSessions.Add(UserSession.Start(sessionId, userId, device, ip, expiresAt, now));
        await db.SaveChangesAsync(ct);
        cache.Set(sessionId, userId, active: true);
    }

    public async ValueTask<bool> IsActiveAsync(int userId, Guid sessionId, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        if (cache.TryGet(sessionId, out var cachedUserId, out var active) && cachedUserId == userId)
            return active;

        var stored = await db.UserSessions.AsNoTracking()
            .Where(s => s.Id == sessionId && s.UserId == userId)
            .Select(s => new { s.RevokedAt, s.ExpiresAt })
            .FirstOrDefaultAsync(ct);

        var isValid = stored is not null && stored.RevokedAt is null && stored.ExpiresAt > now;
        cache.Set(sessionId, userId, isValid);
        return isValid;
    }

    public async Task RevokeAsync(int userId, Guid sessionId, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        await db.UserSessions
            .Where(s => s.Id == sessionId && s.UserId == userId && s.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, (DateTime?)now), ct);
        cache.MarkRevoked(sessionId, userId);
    }

    public async Task<IReadOnlyList<Guid>> RevokeOthersAsync(int userId, Guid keepSessionId, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var ids = await db.UserSessions.AsNoTracking()
            .Where(s => s.UserId == userId && s.Id != keepSessionId && s.RevokedAt == null && s.ExpiresAt > now)
            .Select(s => s.Id)
            .ToListAsync(ct);

        if (ids.Count > 0)
        {
            await db.UserSessions
                .Where(s => ids.Contains(s.Id))
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, (DateTime?)now), ct);
            foreach (var id in ids) cache.MarkRevoked(id, userId);
        }

        return ids;
    }

    public async Task RevokeAllAsync(int userId, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var ids = await db.UserSessions.AsNoTracking()
            .Where(s => s.UserId == userId && s.RevokedAt == null)
            .Select(s => s.Id)
            .ToListAsync(ct);

        if (ids.Count == 0) return;

        await db.UserSessions
            .Where(s => ids.Contains(s.Id))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, (DateTime?)now), ct);
        foreach (var id in ids) cache.MarkRevoked(id, userId);
    }
}
