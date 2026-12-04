using DigitalVault.BLL.Common;
using DigitalVault.BLL.DTOs.Assets;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;

namespace DigitalVault.BLL.Services.Vaults;

public sealed class AllocationService : IAllocationService
{
    private readonly IVaultRepository _vaults;
    private readonly IAssetRepository _assets;
    private readonly IAllocationRepository _allocations;
    private readonly VaultChangeGuard _guard;
    private readonly BeneficiaryAllocator _allocator;
    private readonly IAuditService _audit;
    private readonly ITransactionManager _tx;
    private readonly ICurrentUser _currentUser;

    public AllocationService(
        IVaultRepository vaults,
        IAssetRepository assets,
        IAllocationRepository allocations,
        VaultChangeGuard guard,
        BeneficiaryAllocator allocator,
        IAuditService audit,
        ITransactionManager tx,
        ICurrentUser currentUser)
    {
        _vaults = vaults;
        _assets = assets;
        _allocations = allocations;
        _guard = guard;
        _allocator = allocator;
        _audit = audit;
        _tx = tx;
        _currentUser = currentUser;
    }

    public async Task<VaultAllocationsDto> ListAsync(int vaultId, CancellationToken ct = default)
    {
        var ownerId = _currentUser.RequireUserId();
        _ = await _vaults.GetOwnedAsync(vaultId, ownerId, ct) ?? throw new NotFoundException();

        // Two queries (assets, allocations) grouped in memory: no per-asset round trip.
        var assets = await _assets.GetActiveNamesAsync(vaultId, ownerId, ct);
        var rows = await _allocations.GetActiveInVaultAsync(vaultId, ownerId, ct);
        var byAsset = rows.ToLookup(r => r.AssetId);

        return new VaultAllocationsDto(vaultId, assets.Select(a =>
        {
            var items = byAsset[a.AssetId]
                .Select(r => new AllocationDto(r.AssignmentId, r.BeneficiaryId, r.FullName, r.Email, r.Allocation, r.ConcurrencyStamp))
                .ToList();
            return new AssetAllocationsDto(a.AssetId, a.AssetName, a.AssetType, items.Sum(i => i.Percentage), items);
        }).ToList());
    }

    public async Task<AllocationDto> UpdateAsync(int vaultId, int allocationId, UpdateAllocationRequest request, CancellationToken ct = default)
    {
        var ownerId = _currentUser.RequireUserId();
        var errors = new FieldErrors();
        errors.Add("percentage", AllocationRules.PercentageError(request.Percentage));
        if (request.Version == Guid.Empty)
        {
            errors.Add("version", "Version is required.");
        }

        errors.ThrowIfAny();

        return await _tx.ExecuteAsync(async token =>
        {
            var vault = await _vaults.GetOwnedForUpdateAsync(vaultId, ownerId, token) ?? throw new NotFoundException();
            var allocation = await _allocations.GetOwnedForUpdateAsync(vaultId, allocationId, ownerId, token) ?? throw new NotFoundException();
            await _guard.EnsureEditableAsync(vault, token);
            if (allocation.ConcurrencyStamp != request.Version)
            {
                throw new ConflictException("The allocation was modified by someone else. Reload and try again.", ConcurrencyRetry.ConflictCode);
            }

            // Includes this allocation (same tracked instance), so the others are everything but its own id.
            var active = await _allocations.GetActiveByAssetForUpdateAsync(allocation.AssetId, token);
            var total = active.Where(a => a.AssignmentId != allocation.AssignmentId).Sum(a => a.Allocation) + request.Percentage;
            if (total > 100)
            {
                throw new BusinessRuleException("The total allocation for an asset cannot exceed 100%.", "ALLOCATION_EXCEEDS_100");
            }

            allocation.Allocation = request.Percentage;
            _assets.Touch(allocation.Asset); // serialises concurrent changes of this asset's allocations
            _audit.Record(AuditActions.AllocationUpdated, ownerId, true, allocation.AssignmentId, "BeneficiaryAssignment");
            await _tx.SaveChangesAsync(token); // refreshes the allocation's version
            return BeneficiaryAllocator.ToDto(allocation, allocation.Beneficiary);
        }, ct: ct);
    }

    public async Task RevokeAsync(int vaultId, int allocationId, CancellationToken ct = default)
    {
        var ownerId = _currentUser.RequireUserId();
        await _tx.ExecuteAsync(async token =>
        {
            var vault = await _vaults.GetOwnedForUpdateAsync(vaultId, ownerId, token) ?? throw new NotFoundException();
            var allocation = await _allocations.GetOwnedForUpdateAsync(vaultId, allocationId, ownerId, token) ?? throw new NotFoundException();
            await _guard.EnsureEditableAsync(vault, token);

            allocation.Status = BeneficiaryAssignmentStatus.Revoked; // the Beneficiary role stays
            _assets.Touch(allocation.Asset);
            _audit.Record(AuditActions.AllocationRevoked, ownerId, true, allocation.AssignmentId, "BeneficiaryAssignment");
        }, ct: ct);
    }

    public async Task<IReadOnlyList<VaultBeneficiaryDto>> ListBeneficiariesAsync(int vaultId, CancellationToken ct = default)
    {
        var ownerId = _currentUser.RequireUserId();
        _ = await _vaults.GetOwnedAsync(vaultId, ownerId, ct) ?? throw new NotFoundException();
        var rows = await _allocations.GetBeneficiariesInVaultAsync(vaultId, ownerId, ct);
        return rows.Select(r => new VaultBeneficiaryDto(r.BeneficiaryId, r.FullName, r.Email, r.AssetCount, r.TotalPercentage)).ToList();
    }

    public async Task RemoveBeneficiaryAsync(int vaultId, int beneficiaryId, CancellationToken ct = default)
    {
        var ownerId = _currentUser.RequireUserId();
        await _tx.ExecuteAsync(async token =>
        {
            var vault = await _vaults.GetOwnedForUpdateAsync(vaultId, ownerId, token) ?? throw new NotFoundException();
            var active = await _allocations.GetActiveForBeneficiaryForUpdateAsync(vaultId, beneficiaryId, ownerId, token);
            if (active.Count == 0)
            {
                throw new NotFoundException();
            }

            await _guard.EnsureEditableAsync(vault, token);

            foreach (var allocation in active)
            {
                allocation.Status = BeneficiaryAssignmentStatus.Revoked; // the Beneficiary role stays
                _assets.Touch(allocation.Asset);
                _audit.Record(AuditActions.AllocationRevoked, ownerId, true, allocation.AssignmentId, "BeneficiaryAssignment");
            }

            _audit.Record(AuditActions.BeneficiaryRemoved, ownerId, true, vault.VaultId, "Vault");
        }, ct: ct);
    }

    public async Task<IReadOnlyList<VaultAllocationCreatedDto>> CreateForVaultAsync(int vaultId, AllocationRequest request, CancellationToken ct = default)
    {
        var ownerId = _currentUser.RequireUserId();
        var errors = new FieldErrors();
        BeneficiaryAllocator.Validate(request, string.Empty, errors);
        errors.ThrowIfAny();

        return await _tx.ExecuteAsync(async token =>
        {
            var vault = await _vaults.GetOwnedForUpdateAsync(vaultId, ownerId, token) ?? throw new NotFoundException();
            await _guard.EnsureEditableAsync(vault, token);

            var assets = await _assets.GetActiveInVaultForUpdateAsync(vaultId, token);
            if (assets.Count == 0)
            {
                throw new BusinessRuleException("The vault has no assets to allocate.", "VAULT_HAS_NO_ASSETS");
            }

            // Every asset and the vault change, so a concurrent allocation/asset creation in this vault conflicts (409).
            _vaults.Touch(vault);
            foreach (var asset in assets)
            {
                _assets.Touch(asset);
            }

            var created = await _allocator.AddToAssetsAsync(assets, vaultId, ownerId, request, token);
            await _tx.SaveChangesAsync(token); // assigns the allocation ids
            foreach (var (assignment, _) in created)
            {
                _audit.Record(AuditActions.AllocationCreated, ownerId, true, assignment.AssignmentId, "BeneficiaryAssignment");
            }

            var names = assets.ToDictionary(a => a.AssetId, a => a.AssetName);
            return (IReadOnlyList<VaultAllocationCreatedDto>)created
                .Select(c => new VaultAllocationCreatedDto(c.Assignment.AssetId, names[c.Assignment.AssetId],
                    BeneficiaryAllocator.ToDto(c.Assignment, c.Beneficiary)))
                .ToList();
        }, ct: ct);
    }

    public async Task<AllocationDto> CreateAsync(int vaultId, int assetId, AllocationRequest request, CancellationToken ct = default)
    {
        var ownerId = _currentUser.RequireUserId();
        var errors = new FieldErrors();
        BeneficiaryAllocator.Validate(request, string.Empty, errors);
        errors.ThrowIfAny();

        return await _tx.ExecuteAsync(async token =>
        {
            var vault = await _vaults.GetOwnedForUpdateAsync(vaultId, ownerId, token) ?? throw new NotFoundException();
            var asset = await _assets.GetOwnedForUpdateAsync(vaultId, assetId, ownerId, token) ?? throw new NotFoundException();
            await _guard.EnsureEditableAsync(vault, token);

            // Serialises concurrent allocation changes of this asset: the second writer fails the stamp check (409).
            _assets.Touch(asset);

            var created = await _allocator.AddAsync(asset, ownerId, [request], token);
            await _tx.SaveChangesAsync(token); // assigns the allocation id
            _audit.Record(AuditActions.AllocationCreated, ownerId, true, created[0].Assignment.AssignmentId, "BeneficiaryAssignment");
            return BeneficiaryAllocator.ToDto(created[0].Assignment, created[0].Beneficiary);
        }, ct: ct);
    }
}
