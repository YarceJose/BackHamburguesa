using Application.Abstractions;
using Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Security;

/// <summary>Reads the user's security stamp straight from the database (no per-instance cache).</summary>
public sealed class UserSessionStampStore(AppDBContext db) : IUserSessionStamps
{
    public async ValueTask<string?> GetAsync(int userId, CancellationToken ct) =>
        await db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => u.SecurityStamp)
            .FirstOrDefaultAsync(ct);
}
