using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;

namespace DigitalVault.DAL.Repositories.Interfaces;

public interface IHandoverRequestRepository
{
    Task<HandoverRequest?> GetByIdAsync(int requestId, CancellationToken ct = default);

    Task<HandoverRequest?> GetByIdForOwnerAsync(int requestId, int ownerId, CancellationToken ct = default);

    Task<HandoverRequest?> GetByIdForExecutorAsync(int requestId, int executorUserId, CancellationToken ct = default);

    Task<HandoverRequest?> GetDetailForExecutorAsync(int requestId, int executorUserId, CancellationToken ct = default);

    Task<HandoverRequest?> GetByIdForLegalDecisionAsync(int requestId, CancellationToken ct = default);

    Task<HandoverRequest?> GetDetailForLegalVerifierAsync(int requestId, int verifierUserId, CancellationToken ct = default);

    Task<HandoverRequest?> GetForLegalAccessAsync(int requestId, int verifierUserId, CancellationToken ct = default);

    Task<HandoverRequest?> GetByIdForTimelineAsync(int requestId, CancellationToken ct = default);

    Task<HandoverRequest?> GetByIdForConversationAsync(int requestId, CancellationToken ct = default);

    Task<HandoverRequest?> GetOpenByVaultAsync(int vaultId, CancellationToken ct = default);

    Task<bool> HasOpenForVaultAsync(int vaultId, CancellationToken ct = default);

    Task<bool> CaseNumberExistsAsync(string caseNumber, CancellationToken ct = default);

    Task<HandoverCase?> GetCaseForBeneficiaryAsync(int handoverId, int beneficiaryId, CancellationToken ct = default);

    Task<bool> HasUnreceivedCasesAsync(int requestId, int excludeHandoverId, CancellationToken ct = default);

    Task<HandoverDocument?> GetActiveDeathCertificateAsync(int requestId, CancellationToken ct = default);

    /// <summary>True when the case has at least one Active document of type DeathCertificate, SupportingEvidence or AdditionalInformation.</summary>
    Task<bool> HasActiveEvidenceAsync(int requestId, CancellationToken ct = default);

    Task<IReadOnlyList<HandoverDocument>> ListDocumentsAsync(int requestId, CancellationToken ct = default);

    Task<HandoverDocument?> GetDocumentForRequestAsync(int requestId, int documentId, CancellationToken ct = default);

    Task<List<HandoverRequest>> GetExpiredPendingExecutorAsync(DateTime now, int batchSize, CancellationToken ct = default);

    Task<List<HandoverRequest>> GetApprovedReadyForReleaseAsync(DateTime releaseBeforeUtc, int batchSize, CancellationToken ct = default);

    Task<(IReadOnlyList<HandoverRequest> Items, int TotalCount)> ListByExecutorAsync(
        int executorUserId, HandoverRequestStatus? status, int page, int pageSize, CancellationToken ct = default);

    Task<(IReadOnlyList<HandoverRequest> Items, int TotalCount)> ListByVerifierAsync(
        int verifierUserId, HandoverRequestStatus? status, int page, int pageSize, CancellationToken ct = default);

    Task<(IReadOnlyList<HandoverRequest> Items, int TotalCount)> ListAllAsync(
        HandoverRequestStatus? status, int page, int pageSize, CancellationToken ct = default);

    Task<IReadOnlySet<int>> GetExistingCaseAssignmentIdsAsync(int requestId, CancellationToken ct = default);

    Task<IReadOnlyList<HandoverStatusHistory>> ListStatusHistoryAsync(int requestId, CancellationToken ct = default);

    void Add(HandoverRequest request);

    void AddDocument(HandoverDocument document);

    void AddStatusHistory(HandoverStatusHistory history);

    void AddCase(HandoverCase handoverCase);

    void AddReceipt(BeneficiaryReceipt receipt);

    void SetExpectedConcurrencyStamp(HandoverRequest request, Guid expectedStamp);
}
