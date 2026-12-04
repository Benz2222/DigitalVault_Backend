using DigitalVault.BLL.DTOs.Common;

namespace DigitalVault.BLL.DTOs.Assets;

/// <param name="Version">The allocation version read earlier; a stale version is rejected with 409.</param>
public sealed record UpdateAllocationRequest(decimal Percentage, Guid Version);

/// <summary>One Active asset of the vault with its Active allocations. <c>TotalPercentage</c> is 0 when there are none.</summary>
public sealed record AssetAllocationsDto(
    int AssetId,
    string AssetName,
    [property: ApiValues(ApiValueSets.AssetCategories)]
    string Category,
    decimal TotalPercentage,
    IReadOnlyList<AllocationDto> Allocations);

public sealed record VaultAllocationsDto(int VaultId, IReadOnlyList<AssetAllocationsDto> Assets);

/// <summary>An allocation created by "add a person to the whole vault", with the asset it belongs to.</summary>
public sealed record VaultAllocationCreatedDto(int AssetId, string AssetName, AllocationDto Allocation);

/// <summary>A person with Active allocations in the vault. <c>BeneficiaryId</c> is the user id.</summary>
public sealed record VaultBeneficiaryDto(int BeneficiaryId, string FullName, string Email, int AssetCount, decimal TotalPercentage);
