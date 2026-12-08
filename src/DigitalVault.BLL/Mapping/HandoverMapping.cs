using DigitalVault.BLL.Common;
using DigitalVault.BLL.DTOs.Handover;
using DigitalVault.BLL.DTOs.Legal;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;

namespace DigitalVault.BLL.Mapping;

internal static class HandoverMapping
{
    public static HandoverCaseSummaryDto ToSummaryDto(
        this HandoverRequest request,
        string? vaultName = null,
        int? ownerId = null,
        string? ownerName = null,
        string? executorName = null)
    {
        var resolvedExecutorName = request.ExecutorId is null
            ? null
            : executorName ?? (request.Executor is not null && request.Executor.UserId == request.ExecutorId
                ? request.Executor.FullName
                : null);

        return new(
            request.RequestId,
            request.CaseNumber,
            request.VaultId,
            vaultName ?? request.Vault?.VaultName ?? string.Empty,
            ownerId ?? request.Vault?.OwnerId ?? 0,
            ownerName ?? request.Vault?.Owner?.FullName ?? string.Empty,
            request.ExecutorId,
            resolvedExecutorName,
            request.RequestType.ToString(),
            request.Status.ToString(),
            request.InitiatedAt,
            request.ExecutorAcceptDeadline,
            request.SubmittedAt,
            request.ReleasedAt,
            request.CompletedAt,
            request.DeclinedAt,
            request.DeclineReason,
            request.CancelledAt,
            request.CancelReason,
            request.ConcurrencyStamp);
    }

    public static HandoverDocumentDto ToDto(this HandoverDocument document)
    {
        VerifySignatureResultDto? lastVerification = document.LastVerifiedAt is DateTime verifiedAt
            && document.LastVerifiedValid is bool valid
            && document.LastVerifiedSigner is not null
            && document.LastVerifiedAlgorithm is not null
            && document.LastVerifiedProvider is not null
                ? new VerifySignatureResultDto(
                    valid,
                    document.LastVerifiedSigner,
                    document.LastVerifiedAlgorithm,
                    verifiedAt,
                    document.LastVerifiedProvider)
                : null;

        return new(
            document.HandoverDocumentId,
            document.RequestId,
            document.DocumentType.ToString(),
            document.Status.ToString(),
            document.FileName,
            document.FileType,
            document.Sha256,
            document.SizeBytes,
            document.ReviewRound,
            document.UploadedBy,
            document.CreatedAt,
            lastVerification);
    }

    public static HandoverReviewSummaryDto ToSummaryDto(this LegalVerification verification)
        => new(
            verification.VerificationId,
            verification.Round,
            verification.Status.ToString(),
            verification.AssignmentMethod.ToString(),
            verification.SubmissionNote,
            verification.Comment,
            verification.SubmittedAt,
            verification.ReviewedAt,
            verification.VerifierId,
            verification.Verifier?.FullName);

    public static (int? VerifierId, string? VerifierName) ResolveCurrentVerifier(
        this IEnumerable<LegalVerification> verifications)
    {
        var current = verifications
            .Where(v => v.Status == LegalVerificationStatus.Pending)
            .OrderByDescending(v => v.Round)
            .ThenByDescending(v => v.VerificationId)
            .FirstOrDefault()
            ?? verifications
                .OrderByDescending(v => v.Round)
                .ThenByDescending(v => v.VerificationId)
                .FirstOrDefault();

        return current is null
            ? (null, null)
            : (current.VerifierId, current.Verifier?.FullName);
    }

    public static CaseTimelineEntryDto ToTimelineDto(
        this HandoverStatusHistory history,
        bool maskVerifierIdentity = false)
    {
        var actorName = maskVerifierIdentity
            && string.Equals(history.ActorRole, RoleNames.LegalVerifier, StringComparison.OrdinalIgnoreCase)
            ? null
            : history.ActorUser?.FullName;

        return new CaseTimelineEntryDto(
            history.HistoryId,
            history.FromStatus?.ToString(),
            history.ToStatus.ToString(),
            history.Action,
            history.ActorRole,
            actorName,
            history.Reason,
            history.OccurredAt);
    }

    public static HandoverBeneficiaryProgressDto ToProgressDto(
        this BeneficiaryAssignment assignment,
        HandoverCase? handoverCase)
        => new(
            assignment.AssignmentId,
            assignment.BeneficiaryId,
            assignment.Beneficiary?.FullName ?? string.Empty,
            assignment.Allocation,
            handoverCase?.HandoverId,
            (handoverCase?.Status ?? HandoverCaseStatus.Pending).ToString(),
            handoverCase?.GrantedAt,
            handoverCase?.FirstAccessedAt,
            handoverCase?.ReceivedAt,
            handoverCase?.RevokedAt,
            handoverCase?.CompletedAt);
}
