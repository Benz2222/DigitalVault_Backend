using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;

namespace DigitalVault.DAL.Repositories.Interfaces;

public interface IOtpChallengeRepository
{
    void Add(OtpChallenge challenge);

    /// <summary>Newest challenge for the user and purpose, consumed or not (tracked).</summary>
    Task<OtpChallenge?> GetLatestAsync(int userId, OtpPurpose purpose, CancellationToken ct = default);

    /// <summary>Newest challenge that has not been consumed (tracked).</summary>
    Task<OtpChallenge?> GetLatestUnconsumedAsync(int userId, OtpPurpose purpose, CancellationToken ct = default);

    /// <summary>All challenges not yet consumed (tracked).</summary>
    Task<List<OtpChallenge>> GetUnconsumedAsync(int userId, OtpPurpose purpose, CancellationToken ct = default);

    /// <summary>All unconsumed challenges of the user, whatever the purpose (tracked).</summary>
    Task<List<OtpChallenge>> GetAllUnconsumedForUserAsync(int userId, CancellationToken ct = default);
}
