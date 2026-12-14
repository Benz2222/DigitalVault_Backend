using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;

namespace DigitalVault.DAL.Repositories.Interfaces;

public interface IInvitationRepository
{
    /// <summary>The most recent invitation of the vault and type (any status), untracked, or null.</summary>
    Task<Invitation?> GetLatestForVaultAsync(int vaultId, InvitationType type, CancellationToken ct = default);

    /// <summary>Tracked Pending row of the vault and type (expired or not), or null.</summary>
    Task<Invitation?> GetPendingForUpdateAsync(int vaultId, InvitationType type, CancellationToken ct = default);

    /// <summary>Tracked invitation of the vault, only when that vault belongs to the owner.</summary>
    Task<Invitation?> GetForOwnerAsync(int invitationId, int vaultId, int ownerId, CancellationToken ct = default);

    /// <summary>Untracked invitation with Vault and its Owner loaded, found by the token hash.</summary>
    Task<Invitation?> GetByTokenHashAsync(string tokenHash, CancellationToken ct = default);

    /// <summary>Untracked Pending, not expired invitations of the normalized email with Vault and Owner loaded.</summary>
    Task<IReadOnlyList<Invitation>> ListPendingForEmailAsync(string normalizedEmail, DateTime now, CancellationToken ct = default);

    /// <summary>Tracked invitation addressed to the normalized email (Vault and Owner loaded), or null.</summary>
    Task<Invitation?> GetForEmailAsync(int invitationId, string normalizedEmail, CancellationToken ct = default);

    /// <summary>Tracked Pending invitations whose expiry has passed (Vault and Owner loaded).</summary>
    Task<List<Invitation>> GetExpiredPendingAsync(DateTime now, int batchSize, CancellationToken ct = default);

    /// <summary>CreatedAt of the owner's newest invitation to the normalized email (any vault, any status), or null.</summary>
    Task<DateTime?> GetLatestCreatedAtForOwnerAndEmailAsync(int ownerId, string normalizedEmail, CancellationToken ct = default);

    /// <summary>Number of invitations the owner created at or after <paramref name="since"/> (any vault, any status).</summary>
    Task<int> CountCreatedByOwnerSinceAsync(int ownerId, DateTime since, CancellationToken ct = default);

    void Add(Invitation invitation);
}
