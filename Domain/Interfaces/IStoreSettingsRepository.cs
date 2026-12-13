using Domain.Entities;

namespace Domain.Interfaces;

public interface IStoreSettingsRepository
{
    /// <summary>Returns the single settings row, creating it with defaults if missing.</summary>
    Task<StoreSettings> GetAsync(CancellationToken ct);

    /// <summary>
    /// Reads the single settings row with a <c>SELECT ... FOR UPDATE</c> row lock. Must run inside a
    /// transaction: it serializes every capacity-sensitive write (order creation, payment approval, sign-in)
    /// so concurrent requests cannot both pass the same limit check.
    /// </summary>
    Task<StoreSettings> GetForUpdateAsync(CancellationToken ct);

    Task SaveChangesAsync(CancellationToken ct);
}
