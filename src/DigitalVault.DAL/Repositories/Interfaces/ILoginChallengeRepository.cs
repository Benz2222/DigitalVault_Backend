using DigitalVault.DAL.Entities;

namespace DigitalVault.DAL.Repositories.Interfaces;

public interface ILoginChallengeRepository
{
    void Add(LoginChallenge challenge);

    /// <summary>Tracked challenge by the SHA-256 hex hash of its opaque id.</summary>
    Task<LoginChallenge?> GetByHashAsync(string challengeHash, CancellationToken ct = default);

    /// <summary>All unconsumed challenges of the user (tracked).</summary>
    Task<List<LoginChallenge>> GetUnconsumedForUserAsync(int userId, CancellationToken ct = default);
}
