namespace Application.Abstractions;

/// <summary>
/// <c>StoreSettings.StaffSessionsRevokedAt</c>, read from the database on every authenticated request
/// so all instances agree immediately after "Cerrar jornada" (no in-memory cache to go stale).
/// </summary>
public interface ISessionRevocation
{
    Task<DateTime?> GetStaffSessionsRevokedAtAsync(CancellationToken ct);
}
