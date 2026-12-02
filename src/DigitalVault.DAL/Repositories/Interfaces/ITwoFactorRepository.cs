using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;

namespace DigitalVault.DAL.Repositories.Interfaces;

/// <summary>Second-factor configuration and recovery codes of a user.</summary>
public interface ITwoFactorRepository
{
    /// <summary>The enabled method of the user (at most one), tracked.</summary>
    Task<TwoFactorAuth?> GetEnabledAsync(int userId, CancellationToken ct = default);

    /// <summary>Tracked row for one method, enabled or still pending.</summary>
    Task<TwoFactorAuth?> GetAsync(int userId, TwoFactorMethod method, CancellationToken ct = default);

    /// <summary>All rows of the user (tracked).</summary>
    Task<List<TwoFactorAuth>> GetAllAsync(int userId, CancellationToken ct = default);

    void Add(TwoFactorAuth entry);

    void RemoveRange(IEnumerable<TwoFactorAuth> entries);

    /// <summary>Tracked, not yet used recovery code with this hash.</summary>
    Task<TwoFactorRecoveryCode?> GetUnusedRecoveryCodeAsync(int userId, string codeHash, CancellationToken ct = default);

    Task<int> CountUnusedRecoveryCodesAsync(int userId, CancellationToken ct = default);

    /// <summary>All recovery codes of the user, used or not (tracked).</summary>
    Task<List<TwoFactorRecoveryCode>> GetRecoveryCodesAsync(int userId, CancellationToken ct = default);

    void AddRecoveryCode(TwoFactorRecoveryCode code);

    void RemoveRecoveryCodes(IEnumerable<TwoFactorRecoveryCode> codes);
}
