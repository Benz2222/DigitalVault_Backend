using DigitalVault.BLL.DTOs.Handover;

namespace DigitalVault.BLL.DTOs.Legal;

public sealed record LegalCaseSummaryDto(
    int CaseId,
    string CaseNumber,
    int VaultId,
    string VaultName,
    int OwnerId,
    string OwnerName,
    int? ExecutorId,
    string? ExecutorName,
    string Status,
    int VerificationId,
    int Round,
    string VerificationStatus,
    DateTime InitiatedAt,
    DateTime? SubmittedAt,
    DateTime? ReleasedAt,
    DateTime? ReviewedAt,
    Guid Version);

public sealed record LegalAllocationDto(
    int AssignmentId,
    int BeneficiaryId,
    string BeneficiaryName,
    decimal Allocation,
    string Status);

public sealed record LegalAssetAllocationSummaryDto(
    int AssetId,
    string AssetName,
    string AssetType,
    string? Description,
    string Status,
    IReadOnlyList<LegalAllocationDto> Allocations);

public sealed record DigitalSignatureSummaryDto(
    int SignatureId,
    int VerificationId,
    int SigningKeyId,
    int SignerId,
    string Algorithm,
    string SignedContentHash,
    string SignedPayload,
    string SignatureData,
    string? PublicKeyFingerprint,
    string? CertificateInfo,
    string Status,
    DateTime SignedAt);

public sealed record LegalReviewRoundDto(
    int VerificationId,
    int Round,
    int VerifierId,
    string VerifierName,
    string Status,
    string AssignmentMethod,
    string? SubmissionNote,
    string? Comment,
    DateTime SubmittedAt,
    DateTime? ReviewedAt,
    DigitalSignatureSummaryDto? Signature);

public sealed record LegalCaseDetailDto(
    int CaseId,
    string CaseNumber,
    int VaultId,
    string VaultName,
    string? VaultDescription,
    int OwnerId,
    string OwnerName,
    int? ExecutorId,
    string? ExecutorName,
    string RequestType,
    string Status,
    int CurrentRound,
    bool CanDecide,
    DateTime InitiatedAt,
    DateTime? SubmittedAt,
    DateTime? ReleasedAt,
    DateTime? CompletedAt,
    DateTime? CancelledAt,
    string? CancelReason,
    Guid Version,
    IReadOnlyList<LegalAssetAllocationSummaryDto> Assets,
    IReadOnlyList<HandoverDocumentDto> Documents,
    IReadOnlyList<LegalReviewRoundDto> Reviews,
    IReadOnlyList<CaseTimelineEntryDto> Timeline);

public sealed record VerifySignatureResultDto(
    bool Valid,
    string Signer,
    string Algorithm,
    DateTime VerifiedAt,
    string Provider);

public sealed record ApproveCaseRequest(string? Comment, string? Version = null);

public sealed record RejectCaseRequest(string Comment, string? Version = null);

public sealed record RequestAdditionalInfoRequest(string Comment, string? Version = null);

public sealed record LegalDecisionResultDto(
    int CaseId,
    string CaseNumber,
    int VerificationId,
    int Round,
    string VerificationStatus,
    string CaseStatus,
    string VaultStatus,
    string? Comment,
    DateTime DecidedAt,
    DateTime? ReleasedAt,
    int GrantsCreated,
    Guid Version,
    DigitalSignatureSummaryDto? Signature);

public sealed record LegalHistoryItemDto(
    int VerificationId,
    int CaseId,
    string CaseNumber,
    int VaultId,
    string VaultName,
    int OwnerId,
    string OwnerName,
    int? ExecutorId,
    string? ExecutorName,
    int Round,
    string Decision,
    string CaseStatus,
    string? Comment,
    DateTime SubmittedAt,
    DateTime? ReviewedAt,
    DigitalSignatureSummaryDto? Signature);
