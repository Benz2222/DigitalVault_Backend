using DigitalVault.DAL.Entities;

namespace DigitalVault.DAL.Repositories.Interfaces;

public interface IRefreshTokenRepository
{
    void Add(RefreshToken token);

    /// <summary>Tracked token by SHA-256 hex hash.</summary>
    Task<RefreshToken?> GetByHashAsync(string tokenHash, CancellationToken ct = default);

    /// <summary>Tracked, not yet revoked tokens of a family.</summary>
    Task<List<RefreshToken>> GetUnrevokedInFamilyAsync(Guid familyId, CancellationToken ct = default);

    /// <summary>Tracked, not yet revoked tokens of one family that belong to the user (empty when the family is not theirs).</summary>
    Task<List<RefreshToken>> GetUnrevokedInFamilyForUserAsync(Guid familyId, int userId, CancellationToken ct = default);

    /// <summary>Tracked, not yet revoked tokens of the user (all sessions).</summary>
    Task<List<RefreshToken>> GetUnrevokedByUserAsync(int userId, CancellationToken ct = default);

    /// <summary>Untracked view of the live sessions of the user (one per token family with an unrevoked, unexpired token).</summary>
    Task<IReadOnlyList<SessionRecord>> GetActiveSessionsAsync(int userId, DateTime now, CancellationToken ct = default);
}

/// <summary>A live session = token family. CreatedAt is the first token of the family, LastUsedAt the newest.</summary>
public sealed record SessionRecord(
    Guid FamilyId, string? Ip, string? UserAgent, DateTime CreatedAt, DateTime LastUsedAt, DateTime ExpiresAt);
