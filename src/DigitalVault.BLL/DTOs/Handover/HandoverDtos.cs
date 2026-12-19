using DigitalVault.BLL.DTOs.Legal;

namespace DigitalVault.BLL.DTOs.Handover;

public sealed record HandoverCaseSummaryDto(
    int CaseId,
    string CaseNumber,
    int VaultId,
    string VaultName,
    int OwnerId,
    string OwnerName,
    int? ExecutorId,
    string? ExecutorName,
    string RequestType,
    string Status,
    DateTime InitiatedAt,
    DateTime? ExecutorAcceptDeadline,
    DateTime? SubmittedAt,
    DateTime? ReleasedAt,
    DateTime? CompletedAt,
    DateTime? DeclinedAt,
    string? DeclineReason,
    DateTime? CancelledAt,
    string? CancelReason,
    Guid Version);

public sealed record HandoverBeneficiaryProgressDto(
    int AssignmentId,
    int BeneficiaryId,
    string BeneficiaryName,
    decimal Allocation,
    int? HandoverId,
    string Status,
    DateTime? GrantedAt,
    DateTime? FirstAccessedAt,
    DateTime? ReceivedAt,
    DateTime? RevokedAt,
    DateTime? CompletedAt);

public sealed record HandoverAssetProgressDto(
    int AssetId,
    string AssetName,
    string AssetType,
    string? Description,
    string Status,
    string? HandoverInstructions,
    IReadOnlyList<HandoverBeneficiaryProgressDto> Beneficiaries);

public sealed record HandoverReviewSummaryDto(
    int VerificationId,
    int Round,
    string Status,
    string AssignmentMethod,
    string? SubmissionNote,
    string? Comment,
    DateTime SubmittedAt,
    DateTime? ReviewedAt,
    int? VerifierId = null,
    string? VerifierName = null);

public sealed record HandoverDocumentDto(
    int DocumentId,
    int CaseId,
    string DocumentType,
    string Status,
    string FileName,
    string ContentType,
    string Sha256,
    long SizeBytes,
    int ReviewRound,
    int UploadedBy,
    DateTime CreatedAt,
    VerifySignatureResultDto? LastSignatureVerification = null);

public sealed record CaseTimelineEntryDto(
    long HistoryId,
    string? FromStatus,
    string ToStatus,
    string Action,
    string? ActorRole,
    string? ActorName,
    string? Reason,
    DateTime OccurredAt);

public sealed record HandoverCaseDetailDto(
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
    string? VaultHandoverInstructions,
    DateTime InitiatedAt,
    DateTime? ExecutorAcceptDeadline,
    DateTime? SubmittedAt,
    DateTime? ReleasedAt,
    DateTime? CompletedAt,
    DateTime? DeclinedAt,
    string? DeclineReason,
    DateTime? CancelledAt,
    string? CancelReason,
    Guid Version,
    IReadOnlyList<HandoverAssetProgressDto> Assets,
    IReadOnlyList<HandoverDocumentDto> Documents,
    IReadOnlyList<HandoverReviewSummaryDto> Reviews,
    IReadOnlyList<CaseTimelineEntryDto> Timeline,
    int? CurrentVerifierId = null,
    string? CurrentVerifierName = null,
    DateTime? OwnerLastProofOfLifeAt = null,
    DateTime? OwnerProofOfLifeDueAt = null,
    string? OwnerProofOfLifeStatus = null,
    int? OwnerProofOfLifeOverdueDays = null);

public sealed record DeclineCaseRequest(string Reason);

public sealed record SubmitHandoverRequest(string? Note);

public sealed record ReleaseHandoverRequest(string? Note = null);

public sealed record CompleteHandoverRequest(string? Note = null);

public sealed record UploadHandoverDocumentRequest(
    Stream Content,
    string FileName,
    string ContentType,
    long Length,
    string? DocumentType);

public sealed record HandoverFileDownloadDto(
    byte[] Content,
    string FileName,
    string ContentType);
