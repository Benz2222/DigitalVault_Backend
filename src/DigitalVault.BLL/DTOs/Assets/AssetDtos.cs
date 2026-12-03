using DigitalVault.BLL.DTOs.Common;

namespace DigitalVault.BLL.DTOs.Assets;

/// <summary>Beneficiary share of one asset. <c>Percentage</c> is greater than 0 and at most 100 with at most 2 decimals.</summary>
public sealed record AllocationRequest(string Email, decimal Percentage);

/// <param name="Name">Plain text (not encrypted): no secrets.</param>
/// <param name="Category">One of BankAccount, Cryptocurrency, EmailAccount, SocialMedia, CloudStorage, Credential, Document, Other.</param>
/// <param name="Description">Plain text (not encrypted): no secrets.</param>
/// <param name="Secret">Optional JSON object of string key/value pairs (max 20 fields, key up to 50 and value up to 4000 characters); stored encrypted.</param>
/// <param name="Beneficiaries">Optional allocations created together with the asset (all or nothing).</param>
public sealed record CreateAssetRequest(
    string Name,
    [property: ApiValues(ApiValueSets.AssetCategories)]
    string Category,
    string? Description,
    Dictionary<string, string>? Secret,
    List<AllocationRequest>? Beneficiaries);

/// <param name="Secret">Omitted or null keeps the stored secret, a non-empty object replaces it, an empty object clears it.</param>
/// <param name="Version">The value read from the asset; a stale version is rejected with 409.</param>
public sealed record UpdateAssetRequest(
    string Name,
    [property: ApiValues(ApiValueSets.AssetCategories)]
    string Category,
    string? Description,
    Dictionary<string, string>? Secret,
    Guid Version);

public sealed record AllocationDto(
    int AllocationId,
    int BeneficiaryId,
    string BeneficiaryName,
    string BeneficiaryEmail,
    decimal Percentage,
    Guid Version);

/// <summary>List item. The secret is never included, only whether one exists.</summary>
public sealed record AssetSummaryDto(
    int Id,
    int VaultId,
    string Name,
    [property: ApiValues(ApiValueSets.AssetCategories)]
    string Category,
    string? Description,
    bool HasSecret,
    decimal AllocatedPercentage,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    Guid Version);

/// <param name="HandoverInstructions">Decrypted instructions for the beneficiaries (null when none). Only in detail responses, never in lists.</param>
public sealed record AssetDetailDto(
    int Id,
    int VaultId,
    string Name,
    [property: ApiValues(ApiValueSets.AssetCategories)]
    string Category,
    string? Description,
    bool HasSecret,
    decimal AllocatedPercentage,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    Guid Version,
    IReadOnlyList<AllocationDto> Allocations,
    string? HandoverInstructions);

/// <summary>Decrypted secret (empty when the asset has none). Only returned by the dedicated secret endpoint.</summary>
public sealed record AssetSecretDto(Dictionary<string, string> Secret);
