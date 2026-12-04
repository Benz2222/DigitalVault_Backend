using DigitalVault.BLL.Common;
using DigitalVault.BLL.DTOs.Owner;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Interfaces;
using DigitalVault.DAL.Repositories.Interfaces;

namespace DigitalVault.BLL.Services.Owner;

public sealed class OwnerOverviewService : IOwnerOverviewService
{
    private readonly IOwnerOverviewRepository _overview;
    private readonly IVaultRepository _vaults;
    private readonly IProofOfLifeService _proofOfLife;
    private readonly ICurrentUser _currentUser;

    public OwnerOverviewService(
        IOwnerOverviewRepository overview, IVaultRepository vaults, IProofOfLifeService proofOfLife, ICurrentUser currentUser)
    {
        _overview = overview;
        _vaults = vaults;
        _proofOfLife = proofOfLife;
        _currentUser = currentUser;
    }

    public async Task<OwnerDashboardDto> GetDashboardAsync(CancellationToken ct = default)
    {
        var ownerId = _currentUser.RequireUserId();
        var row = await _overview.GetDashboardAsync(ownerId, ct);
        var proofOfLife = await _proofOfLife.GetAsync(ct);
        return new OwnerDashboardDto(
            row.VaultCount,
            row.AssetCount,
            new AllocationSummaryDto(row.FullyAllocatedAssets, row.PartiallyAllocatedAssets, row.UnallocatedAssets),
            row.BeneficiaryCount,
            new ExecutorSummaryDto(row.VaultsWithExecutor, row.VaultCount - row.VaultsWithExecutor),
            row.OpenHandoverCases,
            proofOfLife);
    }

    public async Task<VaultReadinessDto> GetReadinessAsync(int vaultId, CancellationToken ct = default)
    {
        var ownerId = _currentUser.RequireUserId();
        _ = await _vaults.GetOwnedAsync(vaultId, ownerId, ct) ?? throw new NotFoundException();
        var row = await _overview.GetReadinessAsync(vaultId, ownerId, ct);

        var notFull = row.Assets.Where(a => a.AllocatedPercentage != 100m).ToList();
        var items = new List<ReadinessItemDto>
        {
            new("HAS_ASSETS", row.Assets.Count > 0,
                row.Assets.Count > 0 ? "The vault has assets." : "The vault has no assets yet."),
            new("ASSETS_FULLY_ALLOCATED", row.Assets.Count > 0 && notFull.Count == 0,
                row.Assets.Count == 0 ? "Add assets first."
                : notFull.Count == 0 ? "Every asset is allocated 100%."
                : $"{notFull.Count} asset(s) are not allocated 100%: {string.Join(", ", notFull.Take(5).Select(a => a.AssetName))}."),
            new("BENEFICIARIES_ACTIVE", row.BeneficiariesWithoutActiveAccount == 0,
                row.BeneficiariesWithoutActiveAccount == 0
                    ? "Every beneficiary has an active account."
                    : $"{row.BeneficiariesWithoutActiveAccount} beneficiary account(s) are not active."),
            new("HAS_EXECUTOR", row.HasExecutor,
                row.HasExecutor ? "An executor is nominated or active." : "No executor is nominated yet."),
        };
        return new VaultReadinessDto(vaultId, items.All(i => i.Passed), items);
    }
}
