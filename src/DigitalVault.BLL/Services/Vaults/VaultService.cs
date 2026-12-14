using System.Security.Cryptography;
using System.Text;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.DTOs.Assets;
using DigitalVault.BLL.DTOs.Common;
using DigitalVault.BLL.DTOs.Vaults;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.BLL.Services.Owner;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;

namespace DigitalVault.BLL.Services.Vaults;

public sealed class VaultService : IVaultService
{
    private readonly IVaultRepository _vaults;
    private readonly IAssetRepository _assets;
    private readonly IDocumentRepository _documents;
    private readonly IExecutorAssignmentRepository _executorAssignments;
    private readonly IInvitationRepository _invitations;
    private readonly IProofOfLifeRepository _proofOfLife;
    private readonly VaultChangeGuard _guard;
    private readonly IPlanLimitService _limits;
    private readonly IEncryptionService _encryption;
    private readonly IAuditService _audit;
    private readonly ITransactionManager _tx;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;
    private readonly IRuntimePolicyProvider? _policies;

    public VaultService(
        IVaultRepository vaults,
        IAssetRepository assets,
        IDocumentRepository documents,
        IExecutorAssignmentRepository executorAssignments,
        IInvitationRepository invitations,
        IProofOfLifeRepository proofOfLife,
        VaultChangeGuard guard,
        IPlanLimitService limits,
        IEncryptionService encryption,
        IAuditService audit,
        ITransactionManager tx,
        ICurrentUser currentUser,
        IClock clock,
        IRuntimePolicyProvider? policies = null)
    {
        _vaults = vaults;
        _assets = assets;
        _documents = documents;
        _executorAssignments = executorAssignments;
        _invitations = invitations;
        _proofOfLife = proofOfLife;
        _guard = guard;
        _limits = limits;
        _encryption = encryption;
        _audit = audit;
        _tx = tx;
        _currentUser = currentUser;
        _clock = clock;
        _policies = policies;
    }

    public async Task<PagedResult<VaultDto>> ListAsync(string? status, int page, int pageSize, CancellationToken ct = default)
    {
        var ownerId = _currentUser.RequireUserId();
        PagingRules.Validate(page, pageSize);

        IReadOnlyCollection<VaultStatus> statuses;
        if (string.IsNullOrWhiteSpace(status))
        {
            statuses = Enum.GetValues<VaultStatus>().Where(s => s != VaultStatus.Closed).ToList();
        }
        else if (Enum.TryParse<VaultStatus>(status.Trim(), ignoreCase: true, out var parsed) && Enum.IsDefined(parsed))
        {
            statuses = [parsed];
        }
        else
        {
            throw new ValidationException("One or more validation errors occurred.", new Dictionary<string, string[]>
            {
                ["status"] = [$"Status must be one of: {string.Join(", ", Enum.GetNames<VaultStatus>())}."],
            });
        }

        var rows = await _vaults.GetPageAsync(ownerId, statuses, page, pageSize, ct);
        return new PagedResult<VaultDto>(rows.Items.Select(ToDto).ToList(), page, pageSize, rows.TotalCount);
    }

    public async Task<VaultDto> CreateAsync(CreateVaultRequest request, CancellationToken ct = default)
    {
        var ownerId = _currentUser.RequireUserId();
        var errors = new FieldErrors();
        errors.Add("name", VaultRules.NameError(request.Name));
        errors.Add("description", VaultRules.DescriptionError(request.Description));
        errors.ThrowIfAny();

        return await _tx.ExecuteAsync(async token =>
        {
            await _limits.EnsureCanCreateVaultAsync(ownerId, token); // Free plan: 1 vault; existing vaults are never touched
            var vault = new Vault
            {
                OwnerId = ownerId,
                VaultName = request.Name.Trim(),
                Description = TextUtil.TruncateOrNull(request.Description?.Trim(), VaultRules.DescriptionMaxLength),
                Status = VaultStatus.Active, // no Draft step and no activate endpoint
            };
            _vaults.Add(vault);

            // The proof-of-life schedule starts with the first vault (defaults from the runtime policy, first ping = now).
            var polRow = await _proofOfLife.GetForUpdateAsync(ownerId, token);
            if (polRow is null)
            {
                var (frequencyDays, graceDays) = _policies is not null
                    ? await GetPolicyDefaultsAsync(token)
                    : (ProofOfLifeService.DefaultIntervalDays, ProofOfLifeService.DefaultGraceDays);
                _proofOfLife.Add(ProofOfLifeService.NewRow(ownerId, frequencyDays, graceDays, _clock.UtcNow));
            }
            else
            {
                // An owner who closed all vaults and now starts again gets a fresh schedule (their chosen intervals are kept).
                var live = await _vaults.GetPageAsync(
                    ownerId, [VaultStatus.Active, VaultStatus.UnderHandover, VaultStatus.Released], 1, 1, token);
                if (live.TotalCount == 0)
                {
                    var now = _clock.UtcNow;
                    polRow.Status = ProofOfLifeStatus.Active;
                    polRow.LastPingAt = now;
                    polRow.NextPingDue = now.AddDays(polRow.FrequencyDays);
                    polRow.MissedCount = 0;
                    polRow.LastReminderSentAt = null;
                }
            }

            await _tx.SaveChangesAsync(token); // identity key needed for the audit entry
            _audit.Record(AuditActions.VaultCreated, ownerId, true, vault.VaultId, "Vault");
            return new VaultDto(vault.VaultId, vault.VaultName, vault.Description, vault.Status.ToString(), 0,
                vault.CreatedAt, vault.UpdatedAt, vault.ConcurrencyStamp);
        }, ct: ct);
    }

    public async Task<VaultDetailDto> GetAsync(int vaultId, CancellationToken ct = default)
    {
        var ownerId = _currentUser.RequireUserId();
        var row = await _vaults.GetOwnedAsync(vaultId, ownerId, ct) ?? throw new NotFoundException();
        var instructions = await ReadInstructionsAsync(vaultId, ownerId, ct);
        return new VaultDetailDto(row.VaultId, row.VaultName, row.Description, row.Status.ToString(), row.ActiveAssetCount,
            row.CreatedAt, row.UpdatedAt, row.ConcurrencyStamp, instructions);
    }

    public async Task<VaultDetailDto> UpdateHandoverInstructionsAsync(
        int vaultId, UpdateHandoverInstructionsRequest request, CancellationToken ct = default)
    {
        var ownerId = _currentUser.RequireUserId();
        var errors = new FieldErrors();
        errors.Add("instructions", HandoverInstructionRules.InstructionsError(request.Instructions));
        if (request.Version == Guid.Empty)
        {
            errors.Add("version", "Version is required.");
        }

        errors.ThrowIfAny();

        await _tx.ExecuteAsync(async token =>
        {
            var vault = await _vaults.GetOwnedForUpdateAsync(vaultId, ownerId, token) ?? throw new NotFoundException();
            await _guard.EnsureEditableAsync(vault, token);
            if (vault.ConcurrencyStamp != request.Version)
            {
                throw new ConflictException("The vault was modified by someone else. Reload and try again.", ConcurrencyRetry.ConflictCode);
            }

            if (HandoverInstructionRules.IsEmpty(request.Instructions))
            {
                vault.HandoverInstructionsEncrypted = null;
            }
            else
            {
                // A vault has no data key of its own: the KEK-based service encrypts it, bound to the owner and this vault.
                var kekVersion = _policies is not null
                    ? (int?)(await _policies.GetEncryptionPolicyAsync(token)).ActiveKekVersion
                    : null;
                var plaintext = Encoding.UTF8.GetBytes(request.Instructions!);
                vault.HandoverInstructionsEncrypted = _encryption.Encrypt(plaintext, ownerId, InstructionsPurpose(vault.VaultId), kekVersion);
                CryptographicOperations.ZeroMemory(plaintext);
            }

            _audit.Record(AuditActions.VaultInstructionsUpdated, ownerId, true, vault.VaultId, "Vault");
        }, ct: ct);

        return await GetAsync(vaultId, ct);
    }

    private async Task<string?> ReadInstructionsAsync(int vaultId, int ownerId, CancellationToken ct)
    {
        var encrypted = await _vaults.GetHandoverInstructionsAsync(vaultId, ownerId, ct);
        if (encrypted is null)
        {
            return null;
        }

        var plaintext = _encryption.Decrypt(encrypted, ownerId, InstructionsPurpose(vaultId));
        var text = Encoding.UTF8.GetString(plaintext);
        CryptographicOperations.ZeroMemory(plaintext);
        return text;
    }

    private static string InstructionsPurpose(int vaultId) => $"vault-instructions:{vaultId}";

    public async Task<VaultDetailDto> UpdateAsync(int vaultId, UpdateVaultRequest request, CancellationToken ct = default)
    {
        var ownerId = _currentUser.RequireUserId();
        var errors = new FieldErrors();
        errors.Add("name", VaultRules.NameError(request.Name));
        errors.Add("description", VaultRules.DescriptionError(request.Description));
        if (request.Version == Guid.Empty)
        {
            errors.Add("version", "Version is required.");
        }

        errors.ThrowIfAny();

        await _tx.ExecuteAsync(async token =>
        {
            var vault = await _vaults.GetOwnedForUpdateAsync(vaultId, ownerId, token) ?? throw new NotFoundException();
            await _guard.EnsureEditableAsync(vault, token);
            if (vault.ConcurrencyStamp != request.Version)
            {
                throw new ConflictException("The vault was modified by someone else. Reload and try again.", ConcurrencyRetry.ConflictCode);
            }

            vault.VaultName = request.Name.Trim();
            vault.Description = TextUtil.TruncateOrNull(request.Description?.Trim(), VaultRules.DescriptionMaxLength);
            _audit.Record(AuditActions.VaultUpdated, ownerId, true, vault.VaultId, "Vault");
        }, ct: ct);

        return await GetAsync(vaultId, ct);
    }

    public async Task DeleteAsync(int vaultId, CancellationToken ct = default)
    {
        var ownerId = _currentUser.RequireUserId();
        await _tx.ExecuteAsync(async token =>
        {
            var vault = await _vaults.GetOwnedForUpdateAsync(vaultId, ownerId, token) ?? throw new NotFoundException();
            await _guard.EnsureEditableAsync(vault, token);

            foreach (var asset in await _assets.GetActiveInVaultForUpdateAsync(vault.VaultId, token))
            {
                foreach (var allocation in asset.BeneficiaryAssignments)
                {
                    allocation.Status = BeneficiaryAssignmentStatus.Revoked;
                }

                asset.Status = AssetStatus.Revoked;
            }

            foreach (var document in await _documents.GetActiveByVaultForUpdateAsync(vault.VaultId, token))
            {
                document.Status = AssetDocumentStatus.Revoked; // the encrypted blob is kept
            }

            var openAssignment = await _executorAssignments.GetOpenByVaultAsync(vault.VaultId, token);
            if (openAssignment is not null)
            {
                openAssignment.Status = ExecutorAssignmentStatus.Revoked;
                openAssignment.EndedAt = _clock.UtcNow;
                openAssignment.EndReason = "Vault closed by owner.";
            }

            var pendingInvitation = await _invitations.GetPendingForUpdateAsync(vault.VaultId, InvitationType.Executor, token);
            if (pendingInvitation is not null)
            {
                pendingInvitation.Status = InvitationStatus.Revoked;
                pendingInvitation.RespondedAt = _clock.UtcNow;
                _audit.Record(AuditActions.InvitationRevoked, ownerId, true, pendingInvitation.InvitationId, "Invitation");
            }

            vault.Status = VaultStatus.Closed;
            _audit.Record(AuditActions.VaultDeleted, ownerId, true, vault.VaultId, "Vault");
        }, ct: ct);
    }

    private async Task<(int FrequencyDays, int GraceDays)> GetPolicyDefaultsAsync(CancellationToken ct)
    {
        var policy = await _policies!.GetProofOfLifePolicyAsync(ct);
        return (policy.DefaultFrequencyDays, policy.DefaultGracePeriodDays);
    }

    private static VaultDto ToDto(VaultListItem row)
        => new(row.VaultId, row.VaultName, row.Description, row.Status.ToString(), row.ActiveAssetCount,
            row.CreatedAt, row.UpdatedAt, row.ConcurrencyStamp);
}
