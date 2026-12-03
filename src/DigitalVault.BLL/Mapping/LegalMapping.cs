using DigitalVault.BLL.DTOs.Handover;
using DigitalVault.BLL.DTOs.Legal;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;

namespace DigitalVault.BLL.Mapping;

internal static class LegalMapping
{
    public static LegalCaseSummaryDto ToLegalSummaryDto(this HandoverRequest request, int verifierId)
    {
        var verifierRound = request.LegalVerifications
            .Where(v => v.VerifierId == verifierId)
            .OrderByDescending(v => v.Round)
            .FirstOrDefault();

        return new LegalCaseSummaryDto(
            CaseId: request.RequestId,
            CaseNumber: request.CaseNumber,
            VaultId: request.VaultId,
            VaultName: request.Vault?.VaultName ?? string.Empty,
            OwnerId: request.Vault?.OwnerId ?? 0,
            OwnerName: request.Vault?.Owner?.FullName ?? string.Empty,
            ExecutorId: request.ExecutorId,
            ExecutorName: request.Executor?.FullName,
            Status: request.Status.ToString(),
            VerificationId: verifierRound?.VerificationId ?? 0,
            Round: verifierRound?.Round ?? 0,
            VerificationStatus: verifierRound?.Status.ToString() ?? string.Empty,
            InitiatedAt: request.InitiatedAt,
            SubmittedAt: request.SubmittedAt,
            ReleasedAt: request.ReleasedAt,
            ReviewedAt: verifierRound?.ReviewedAt,
            Version: request.ConcurrencyStamp);
    }

    public static DigitalSignatureSummaryDto ToSummaryDto(this DigitalSignature signature)
        => new(
            SignatureId: signature.SignatureId,
            VerificationId: signature.VerificationId,
            SigningKeyId: signature.SigningKeyId,
            SignerId: signature.SignerId,
            Algorithm: signature.Algorithm.ToString(),
            SignedContentHash: signature.SignedContentHash,
            SignedPayload: signature.SignedPayload,
            SignatureData: signature.SignatureData,
            PublicKeyFingerprint: signature.SigningKey?.PublicKeyFingerprint,
            CertificateInfo: signature.CertificateInfo,
            Status: signature.Status.ToString(),
            SignedAt: signature.SignedAt);

    public static LegalReviewRoundDto ToLegalRoundDto(this LegalVerification verification)
    {
        var validSignature = verification.DigitalSignatures
            .Where(s => s.Status == DigitalSignatureStatus.Valid)
            .OrderByDescending(s => s.SignedAt)
            .ThenByDescending(s => s.SignatureId)
            .FirstOrDefault()
            ?? verification.DigitalSignatures
                .OrderByDescending(s => s.SignedAt)
                .ThenByDescending(s => s.SignatureId)
                .FirstOrDefault();

        return new LegalReviewRoundDto(
            VerificationId: verification.VerificationId,
            Round: verification.Round,
            VerifierId: verification.VerifierId,
            VerifierName: verification.Verifier?.FullName ?? string.Empty,
            Status: verification.Status.ToString(),
            AssignmentMethod: verification.AssignmentMethod.ToString(),
            SubmissionNote: verification.SubmissionNote,
            Comment: verification.Comment,
            SubmittedAt: verification.SubmittedAt,
            ReviewedAt: verification.ReviewedAt,
            Signature: validSignature?.ToSummaryDto());
    }

    public static LegalCaseDetailDto ToLegalDetailDto(this HandoverRequest handover, int actorVerifierId)
    {
        var assets = (handover.Vault?.DigitalAssets ?? [])
            .Where(a => a.Status == AssetStatus.Active)
            .OrderBy(a => a.AssetId)
            .Select(a =>
            {
                var allocations = a.BeneficiaryAssignments
                    .Where(ba => ba.Status == BeneficiaryAssignmentStatus.Active)
                    .OrderBy(ba => ba.AssignmentId)
                    .Select(ba => new LegalAllocationDto(
                        AssignmentId: ba.AssignmentId,
                        BeneficiaryId: ba.BeneficiaryId,
                        BeneficiaryName: ba.Beneficiary?.FullName ?? string.Empty,
                        Allocation: ba.Allocation,
                        Status: ba.Status.ToString()))
                    .ToList();

                return new LegalAssetAllocationSummaryDto(
                    AssetId: a.AssetId,
                    AssetName: a.AssetName,
                    AssetType: a.AssetType,
                    Description: a.Description,
                    Status: a.Status.ToString(),
                    Allocations: allocations);
            })
            .ToList();

        var documents = handover.HandoverDocuments
            .OrderByDescending(d => d.CreatedAt)
            .ThenByDescending(d => d.HandoverDocumentId)
            .Select(d => d.ToDto())
            .ToList();

        var reviews = handover.LegalVerifications
            .OrderBy(v => v.Round)
            .Select(v => v.ToLegalRoundDto())
            .ToList();

        var latestRound = handover.LegalVerifications
            .OrderByDescending(v => v.Round)
            .FirstOrDefault();

        var canDecide = handover.Status == HandoverRequestStatus.Pending_Legal
            && latestRound is not null
            && latestRound.Status == LegalVerificationStatus.Pending
            && latestRound.VerifierId == actorVerifierId;

        var timeline = handover.StatusHistories
            .OrderBy(h => h.OccurredAt)
            .ThenBy(h => h.HistoryId)
            .Select(h => h.ToTimelineDto(maskVerifierIdentity: false))
            .ToList();

        return new LegalCaseDetailDto(
            CaseId: handover.RequestId,
            CaseNumber: handover.CaseNumber,
            VaultId: handover.VaultId,
            VaultName: handover.Vault?.VaultName ?? string.Empty,
            VaultDescription: handover.Vault?.Description,
            OwnerId: handover.Vault?.OwnerId ?? 0,
            OwnerName: handover.Vault?.Owner?.FullName ?? string.Empty,
            ExecutorId: handover.ExecutorId,
            ExecutorName: handover.Executor?.FullName,
            RequestType: handover.RequestType.ToString(),
            Status: handover.Status.ToString(),
            CurrentRound: latestRound?.Round ?? 0,
            CanDecide: canDecide,
            InitiatedAt: handover.InitiatedAt,
            SubmittedAt: handover.SubmittedAt,
            ReleasedAt: handover.ReleasedAt,
            CompletedAt: handover.CompletedAt,
            CancelledAt: handover.CancelledAt,
            CancelReason: handover.CancelReason,
            Version: handover.ConcurrencyStamp,
            Assets: assets,
            Documents: documents,
            Reviews: reviews,
            Timeline: timeline);
    }

    public static LegalHistoryItemDto ToHistoryItemDto(this LegalVerification verification)
    {
        var validSignature = verification.DigitalSignatures
            .Where(s => s.Status == DigitalSignatureStatus.Valid)
            .OrderByDescending(s => s.SignedAt)
            .ThenByDescending(s => s.SignatureId)
            .FirstOrDefault()
            ?? verification.DigitalSignatures
                .OrderByDescending(s => s.SignedAt)
                .ThenByDescending(s => s.SignatureId)
                .FirstOrDefault();

        return new LegalHistoryItemDto(
            VerificationId: verification.VerificationId,
            CaseId: verification.RequestId,
            CaseNumber: verification.Request?.CaseNumber ?? string.Empty,
            VaultId: verification.Request?.VaultId ?? 0,
            VaultName: verification.Request?.Vault?.VaultName ?? string.Empty,
            OwnerId: verification.Request?.Vault?.OwnerId ?? 0,
            OwnerName: verification.Request?.Vault?.Owner?.FullName ?? string.Empty,
            ExecutorId: verification.Request?.ExecutorId,
            ExecutorName: verification.Request?.Executor?.FullName,
            Round: verification.Round,
            Decision: verification.Status.ToString(),
            CaseStatus: verification.Request?.Status.ToString() ?? string.Empty,
            Comment: verification.Comment,
            SubmittedAt: verification.SubmittedAt,
            ReviewedAt: verification.ReviewedAt,
            Signature: validSignature?.ToSummaryDto());
    }
}
