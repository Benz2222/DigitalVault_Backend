using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;

namespace DigitalVault.DAL.Repositories.Interfaces;

/// <summary>A vault the beneficiary has an Active allocation in. No asset data.</summary>
public sealed record DesignationRow(int VaultId, string VaultName, string OwnerName, VaultStatus Status);

/// <summary>A grant (HandoverCase row) of the beneficiary with the asset's display data. No secret and no payload.</summary>
public sealed record GrantRow(
    int GrantId,
    int AssetId,
    string AssetName,
    string AssetType,
    decimal Allocation,
    int VaultId,
    string VaultName,
    int RequestId,
    string CaseNumber,
    HandoverCaseStatus Status,
    DateTime? GrantedAt,
    DateTime? ReceivedAt);

/// <summary>A document of a granted asset, including what is needed to decrypt it. Never returned to the API as is.</summary>
public sealed record GrantDocumentRow(
    int DocumentId,
    int AssetId,
    int OwnerId,
    string FileName,
    string FileType,
    string StoragePath,
    string Sha256);

/// <summary>
/// Beneficiary-side reads. Every query is scoped by the beneficiary and only sees grants that are In_Progress or Received:
/// without such a grant nothing about an asset is visible, whatever allocations exist.
/// </summary>
public interface IBeneficiaryAccessRepository
{
    /// <summary>Vaults where the beneficiary has an Active allocation (one row per vault, by name).</summary>
    Task<IReadOnlyList<DesignationRow>> GetDesignationsAsync(int beneficiaryId, CancellationToken ct = default);

    Task<PagedRows<GrantRow>> GetGrantsPageAsync(int beneficiaryId, int page, int pageSize, CancellationToken ct = default);

    Task<bool> GrantExistsAsync(int grantId, int beneficiaryId, CancellationToken ct = default);

    /// <summary>Tracked grant with Assignment, Asset (incl. payload), the asset's Vault and the Request, or null.</summary>
    Task<HandoverCase?> GetGrantAsync(int grantId, int beneficiaryId, CancellationToken ct = default);

    /// <summary>Active documents of the granted asset (metadata only). Empty when the grant is not the beneficiary's.</summary>
    Task<IReadOnlyList<DocumentRow>> ListGrantDocumentsAsync(int grantId, int beneficiaryId, CancellationToken ct = default);

    /// <summary>An Active document of the granted asset, or null when the grant or document is not reachable.</summary>
    Task<GrantDocumentRow?> GetGrantDocumentAsync(int grantId, int beneficiaryId, int documentId, CancellationToken ct = default);

    /// <summary>Time of the user's newest successful audit entry with this action (used as the step-up marker), or null.</summary>
    Task<DateTime?> GetLatestSuccessfulAuditTimeAsync(int userId, string action, CancellationToken ct = default);
}
