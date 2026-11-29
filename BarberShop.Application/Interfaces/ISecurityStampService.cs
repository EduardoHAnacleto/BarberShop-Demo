namespace BarberShop.Application.Interfaces;

public interface ISecurityStampService
{
    /// <summary>
    /// True when <paramref name="stamp"/> matches the user's current
    /// SecurityStamp. Reads through a short-lived Redis cache so the check
    /// stays cheap on every authenticated request.
    /// </summary>
    Task<bool> ValidateAsync(int userId, string? stamp);

    /// <summary>
    /// Makes the cached stamp for a user unreachable so the next validation
    /// re-reads the database. Call once the rotated stamp (logout / credential
    /// change) is committed, not before, to make revocation take effect
    /// immediately.
    /// </summary>
    Task InvalidateCacheAsync(int userId);
}
