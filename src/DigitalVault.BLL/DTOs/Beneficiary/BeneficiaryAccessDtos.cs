using DigitalVault.BLL.DTOs.Assets;
using DigitalVault.BLL.DTOs.Common;

namespace DigitalVault.BLL.DTOs.Beneficiary;

/// <summary>A vault the caller was designated in. There is deliberately no asset data here.</summary>
/// <param name="Status">The vault's overall status.</param>
public sealed record DesignationDto(
    int VaultId,
    string VaultName,
    string OwnerName,
    [property: ApiValues(ApiValueSets.VaultStatuses)]
    string Status);

/// <param name="ChallengeId">Send it back with the code to verify.</param>
public sealed record StepUpChallengeDto(int ChallengeId, DateTime ExpiresAt);

public sealed record StepUpVerifyRequest(int ChallengeId, string Code);

/// <param name="ValidUntil">Until when the inheritance endpoints accept this verification.</param>
public sealed record StepUpVerifyResponse(DateTime ValidUntil);

/// <summary>One grant of the caller. <c>GrantId</c> is the id used in the inheritance routes. No secret.</summary>
/// <param name="Percentage">The caller's share of the asset.</param>
/// <param name="Status">Grant status: In_Progress (access open) or Received (receipt confirmed).</param>
public sealed record InheritanceSummaryDto(
    int GrantId,
    int AssetId,
    string AssetName,
    [property: ApiValues(ApiValueSets.AssetCategories)]
    string Category,
    decimal Percentage,
    int VaultId,
    string VaultName,
    int CaseId,
    string CaseNumber,
    string Status,
    DateTime? GrantedAt,
    DateTime? ReceivedAt);

/// <summary>The granted asset with its decrypted secret. Only this one asset, never the rest of the vault.</summary>
/// <param name="Secret">Decrypted secret fields (empty when the asset has none).</param>
/// <param name="AssetHandoverInstructions">Decrypted instructions the owner left for this asset (null when none).</param>
/// <param name="VaultHandoverInstructions">Decrypted instructions the owner left for the whole vault (null when none).</param>
public sealed record InheritanceDetailDto(
    int GrantId,
    int AssetId,
    string AssetName,
    [property: ApiValues(ApiValueSets.AssetCategories)]
    string Category,
    string? Description,
    decimal Percentage,
    int VaultId,
    string VaultName,
    int CaseId,
    string CaseNumber,
    string Status,
    DateTime? GrantedAt,
    DateTime? ReceivedAt,
    Dictionary<string, string> Secret,
    string? AssetHandoverInstructions,
    string? VaultHandoverInstructions);
