using DigitalVault.DAL.Context;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.DAL.Repositories.Implementations;

internal sealed class InvitationRepository : IInvitationRepository
{
    private readonly AppDbContext _context;

    public InvitationRepository(AppDbContext context)
    {
        _context = context;
    }

    public Task<Invitation?> GetLatestForVaultAsync(int vaultId, InvitationType type, CancellationToken ct = default)
        => _context.Invitations.AsNoTracking()
            .Where(i => i.VaultId == vaultId && i.InvitationType == type)
            .OrderByDescending(i => i.CreatedAt).ThenByDescending(i => i.InvitationId)
            .FirstOrDefaultAsync(ct);

    public Task<Invitation?> GetPendingForUpdateAsync(int vaultId, InvitationType type, CancellationToken ct = default)
        => _context.Invitations
            .FirstOrDefaultAsync(i => i.VaultId == vaultId && i.InvitationType == type && i.Status == InvitationStatus.Pending, ct);

    public Task<Invitation?> GetForOwnerAsync(int invitationId, int vaultId, int ownerId, CancellationToken ct = default)
        => _context.Invitations
            .FirstOrDefaultAsync(i => i.InvitationId == invitationId
                && i.VaultId == vaultId
                && i.Vault.OwnerId == ownerId, ct);

    public Task<Invitation?> GetByTokenHashAsync(string tokenHash, CancellationToken ct = default)
        => _context.Invitations.AsNoTracking()
            .Include(i => i.Vault).ThenInclude(v => v.Owner)
            .FirstOrDefaultAsync(i => i.TokenHash == tokenHash, ct);

    public async Task<IReadOnlyList<Invitation>> ListPendingForEmailAsync(string normalizedEmail, DateTime now, CancellationToken ct = default)
        => await _context.Invitations.AsNoTracking()
            .Include(i => i.Vault).ThenInclude(v => v.Owner)
            .Where(i => i.Email == normalizedEmail && i.Status == InvitationStatus.Pending && i.ExpiresAt > now)
            .OrderByDescending(i => i.CreatedAt).ThenByDescending(i => i.InvitationId)
            .ToListAsync(ct);

    public Task<Invitation?> GetForEmailAsync(int invitationId, string normalizedEmail, CancellationToken ct = default)
        => _context.Invitations
            .Include(i => i.Vault).ThenInclude(v => v.Owner)
            .FirstOrDefaultAsync(i => i.InvitationId == invitationId && i.Email == normalizedEmail, ct);

    public Task<List<Invitation>> GetExpiredPendingAsync(DateTime now, int batchSize, CancellationToken ct = default)
        => _context.Invitations
            .Include(i => i.Vault).ThenInclude(v => v.Owner)
            .Where(i => i.Status == InvitationStatus.Pending && i.ExpiresAt <= now)
            .OrderBy(i => i.ExpiresAt)
            .Take(batchSize)
            .ToListAsync(ct);

    public async Task<DateTime?> GetLatestCreatedAtForOwnerAndEmailAsync(int ownerId, string normalizedEmail, CancellationToken ct = default)
        => await _context.Invitations.AsNoTracking()
            .Where(i => i.InvitedByUserId == ownerId && i.Email == normalizedEmail)
            .OrderByDescending(i => i.CreatedAt)
            .Select(i => (DateTime?)i.CreatedAt)
            .FirstOrDefaultAsync(ct);

    public Task<int> CountCreatedByOwnerSinceAsync(int ownerId, DateTime since, CancellationToken ct = default)
        => _context.Invitations.AsNoTracking()
            .CountAsync(i => i.InvitedByUserId == ownerId && i.CreatedAt >= since, ct);

    public void Add(Invitation invitation) => _context.Invitations.Add(invitation);
}
