using DigitalVault.DAL.Entities;

namespace DigitalVault.BLL.Interfaces;

/// <summary>Manages ECDSA P-256 signing keys and creates/verifies legal approval signatures (LEG-3).</summary>
public interface ISigningKeyService
{
    Task<DigitalSignature> SignApprovalAsync(
        int requestId,
        string caseNumber,
        int verificationId,
        int round,
        string? deathCertificateSha256,
        int verifierId,
        DateTime signedAt,
        CancellationToken ct = default);

    bool VerifySignature(
        string publicKeyPem,
        string signedPayload,
        string signatureData,
        string? expectedContentHash = null);
}
