using DigitalVault.BLL.Common;
using DigitalVault.BLL.DTOs.Assets;
using DigitalVault.BLL.Exceptions;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;

namespace DigitalVault.BLL.Services.Vaults;

/// <summary>
/// Shared allocation rules for "add allocation" and "create asset with beneficiaries". Runs inside the caller's transaction and
/// never saves: the caller saves, so everything is all-or-nothing. The caller must have changed or touched the asset row so that
/// two concurrent requests on the same asset conflict instead of both passing the 100% check.
/// </summary>
public sealed class BeneficiaryAllocator
{
    private const string NotEligibleMessage = "This person cannot be added as a beneficiary.";

    private readonly IUserRepository _users;
    private readonly IAllocationRepository _allocations;
    private readonly IVaultRepository _vaults;

    public BeneficiaryAllocator(IUserRepository users, IAllocationRepository allocations, IVaultRepository vaults)
    {
        _users = users;
        _allocations = allocations;
        _vaults = vaults;
    }

    /// <summary>Formal checks (no database). <paramref name="prefix"/> is "" or e.g. "beneficiaries[0].".</summary>
    internal static void Validate(AllocationRequest? request, string prefix, FieldErrors errors)
    {
        if (request is null)
        {
            errors.Add(prefix.TrimEnd('.'), "The allocation is required.");
            return;
        }

        errors.Add(prefix + "email", AllocationRules.EmailError(request.Email));
        errors.Add(prefix + "percentage", AllocationRules.PercentageError(request.Percentage));
    }

    internal async Task<List<(BeneficiaryAssignment Assignment, User Beneficiary)>> AddAsync(
        DigitalAsset asset, int ownerId, IReadOnlyList<AllocationRequest> requests, CancellationToken ct)
    {
        var role = await _users.GetRoleByNameAsync(RoleNames.Beneficiary, ct)
            ?? throw new InvalidOperationException("The Beneficiary role is not seeded.");
        var existing = await _allocations.GetActiveByAssetForUpdateAsync(asset.AssetId, ct);

        var resolved = new List<(User User, decimal Percentage)>();
        foreach (var request in requests)
        {
            var user = await ResolveEligibleAsync(request.Email, asset.VaultId, ownerId, ct);

            if (existing.Any(e => e.BeneficiaryId == user.UserId) || resolved.Any(r => r.User.UserId == user.UserId))
            {
                throw new ConflictException("This person already has an allocation for this asset.", "DUPLICATE_BENEFICIARY");
            }

            resolved.Add((user, request.Percentage));
        }

        var total = existing.Sum(e => e.Allocation) + resolved.Sum(r => r.Percentage);
        if (total > 100)
        {
            throw new BusinessRuleException("The total allocation for an asset cannot exceed 100%.", "ALLOCATION_EXCEEDS_100");
        }

        var created = new List<(BeneficiaryAssignment, User)>();
        foreach (var (user, percentage) in resolved)
        {
            if (user.Roles.All(r => r.RoleName != RoleNames.Beneficiary))
            {
                user.Roles.Add(role);
            }

            var assignment = new BeneficiaryAssignment
            {
                AssetId = asset.AssetId,
                BeneficiaryId = user.UserId,
                Allocation = percentage,
                Status = BeneficiaryAssignmentStatus.Active,
            };
            _allocations.Add(assignment);
            created.Add((assignment, user));
        }

        return created;
    }

    /// <summary>
    /// Adds one person to every given asset of the owner's vault (the assets must be loaded with their Active allocations).
    /// All-or-nothing: nothing is saved here. The caller must touch the assets and the vault.
    /// </summary>
    internal async Task<List<(BeneficiaryAssignment Assignment, User Beneficiary)>> AddToAssetsAsync(
        IReadOnlyList<DigitalAsset> assets, int vaultId, int ownerId, AllocationRequest request, CancellationToken ct)
    {
        var role = await _users.GetRoleByNameAsync(RoleNames.Beneficiary, ct)
            ?? throw new InvalidOperationException("The Beneficiary role is not seeded.");
        var user = await ResolveEligibleAsync(request.Email, vaultId, ownerId, ct);

        if (assets.Any(a => a.BeneficiaryAssignments.Any(b => b.Status == BeneficiaryAssignmentStatus.Active && b.BeneficiaryId == user.UserId)))
        {
            throw new ConflictException("This person already has an allocation for an asset of this vault.", "DUPLICATE_BENEFICIARY");
        }

        foreach (var asset in assets)
        {
            var total = asset.BeneficiaryAssignments.Where(b => b.Status == BeneficiaryAssignmentStatus.Active).Sum(b => b.Allocation)
                + request.Percentage;
            if (total > 100)
            {
                throw new BusinessRuleException(
                    $"The total allocation for the asset \"{asset.AssetName}\" cannot exceed 100%.", "ALLOCATION_EXCEEDS_100");
            }
        }

        if (user.Roles.All(r => r.RoleName != RoleNames.Beneficiary))
        {
            user.Roles.Add(role);
        }

        var created = new List<(BeneficiaryAssignment, User)>();
        foreach (var asset in assets)
        {
            var assignment = new BeneficiaryAssignment
            {
                AssetId = asset.AssetId,
                BeneficiaryId = user.UserId,
                Allocation = request.Percentage,
                Status = BeneficiaryAssignmentStatus.Active,
            };
            _allocations.Add(assignment);
            created.Add((assignment, user));
        }

        return created;
    }

    /// <summary>Looks the person up by email and applies the eligibility rules.</summary>
    private async Task<User> ResolveEligibleAsync(string email, int vaultId, int ownerId, CancellationToken ct)
    {
        var user = await _users.GetByEmailWithRolesAsync(EmailNormalizer.Normalize(email), ct);

        // Same answer for "no such account", "not verified/active" and "conflict of interest": nothing extra is revealed.
        if (user is null || user.Status != UserStatus.Active)
        {
            throw new BusinessRuleException(NotEligibleMessage, "BENEFICIARY_NOT_ELIGIBLE");
        }

        if (user.UserId == ownerId)
        {
            throw new BusinessRuleException("You cannot allocate an asset to yourself.", "CANNOT_ALLOCATE_TO_SELF");
        }

        if (await _vaults.IsOpenExecutorAsync(vaultId, user.UserId, ct))
        {
            throw new BusinessRuleException(NotEligibleMessage, "BENEFICIARY_NOT_ELIGIBLE");
        }

        return user;
    }

    internal static AllocationDto ToDto(BeneficiaryAssignment assignment, User beneficiary)
        => new(assignment.AssignmentId, beneficiary.UserId, beneficiary.FullName, beneficiary.Email,
            assignment.Allocation, assignment.ConcurrencyStamp);
}
