using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;

namespace DigitalVault.DAL.Repositories.Interfaces;

public sealed record VerifierCandidateSnapshot(
    int UserId,
    string FullName,
    string Email,
    UserStatus Status,
    DateTime? LockedUntil,
    bool HasLegalVerifierRole,
    bool IsVaultParticipant,
    int PendingVerificationCount,
    bool HasActiveSigningKey,
    bool IsAcceptingCases = true,
    int? ProfileMaxActiveCases = null);

public interface ILegalVerificationRepository
{
    Task<LegalVerification?> GetByIdForVerifierAsync(int verificationId, int verifierUserId, CancellationToken ct = default);

    Task<LegalVerification?> GetPendingByRequestForVerifierAsync(int requestId, int verifierUserId, CancellationToken ct = default);

    Task<LegalVerification?> GetPendingByRequestAsync(int requestId, CancellationToken ct = default);

    Task<LegalVerification?> GetLatestByRequestAsync(int requestId, CancellationToken ct = default);

    Task<int> GetMaxRoundAsync(int requestId, CancellationToken ct = default);

    Task<(IReadOnlyList<LegalVerification> Items, int TotalCount)> ListByVerifierAsync(
        int verifierUserId, LegalVerificationStatus? status, int page, int pageSize, CancellationToken ct = default);

    Task<(IReadOnlyList<LegalVerification> Items, int TotalCount)> ListHistoryByVerifierAsync(
        int verifierUserId, LegalVerificationStatus? decision, int page, int pageSize, CancellationToken ct = default);

    Task<IReadOnlyList<VerifierCandidateSnapshot>> GetEligibleCandidatesAsync(
        int vaultId, int maxActiveCases, DateTime now, CancellationToken ct = default);

    Task<VerifierCandidateSnapshot?> GetCandidateSnapshotAsync(
        int userId, int vaultId, DateTime now, CancellationToken ct = default);

    Task<SigningKey?> GetActiveSigningKeyAsync(int verifierUserId, CancellationToken ct = default);

    Task<int> GetMaxSigningKeyVersionAsync(int verifierUserId, CancellationToken ct = default);

    void Add(LegalVerification verification);

    void AddSignature(DigitalSignature signature);

    void AddSigningKey(SigningKey signingKey);

    void SetExpectedConcurrencyStamp(LegalVerification verification, Guid expectedStamp);
}
