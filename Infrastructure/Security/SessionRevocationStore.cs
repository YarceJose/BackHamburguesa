using Application.Abstractions;
using Domain.Interfaces;

namespace Infrastructure.Security;

/// <summary>Reads the day-close cutoff from <c>StoreSettings</c> on every check (no per-instance cache).</summary>
public sealed class SessionRevocationStore(IStoreSettingsRepository settingsRepo) : ISessionRevocation
{
    public async Task<DateTime?> GetStaffSessionsRevokedAtAsync(CancellationToken ct) =>
        (await settingsRepo.GetAsync(ct)).StaffSessionsRevokedAt;
}
