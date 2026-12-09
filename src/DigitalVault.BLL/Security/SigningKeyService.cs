using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Interfaces;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;

namespace DigitalVault.BLL.Security;

/// <summary>Real ECDSA P-256 key generation, encrypted PKCS#8 storage, signing, and verification (LEG-3).</summary>
public sealed class SigningKeyService : ISigningKeyService
{
    public const string KeyEncryptionPurpose = "legal-signing-key";
    private const string LegacySeedPurpose = "signing-key";

    private static readonly JsonSerializerOptions CanonicalJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    private sealed record ApprovalSignedPayload(
        int RequestId,
        string CaseNumber,
        int VerificationId,
        int Round,
        string? DeathCertificateSha256,
        int VerifierId,
        DateTime SignedAt);

    private readonly ILegalVerificationRepository _legalVerifications;
    private readonly IEncryptionService _encryption;
    private readonly ITransactionManager _tx;
    private readonly IRuntimePolicyProvider? _policies;

    public SigningKeyService(
        ILegalVerificationRepository legalVerifications,
        IEncryptionService encryption,
        ITransactionManager tx,
        IRuntimePolicyProvider? policies = null)
    {
        _legalVerifications = legalVerifications;
        _encryption = encryption;
        _tx = tx;
        _policies = policies;
    }

    public async Task<DigitalSignature> SignApprovalAsync(
        int requestId,
        string caseNumber,
        int verificationId,
        int round,
        string? deathCertificateSha256,
        int verifierId,
        DateTime signedAt,
        CancellationToken ct = default)
    {
        var signingKey = await EnsureActiveSigningKeyAsync(verifierId, signedAt, ct);

        var payloadObj = new ApprovalSignedPayload(
            RequestId: requestId,
            CaseNumber: caseNumber,
            VerificationId: verificationId,
            Round: round,
            DeathCertificateSha256: deathCertificateSha256,
            VerifierId: verifierId,
            SignedAt: signedAt);

        var signedPayload = JsonSerializer.Serialize(payloadObj, CanonicalJsonOptions);
        var payloadBytes = Encoding.UTF8.GetBytes(signedPayload);
        var signedContentHash = Convert.ToHexStringLower(SHA256.HashData(payloadBytes));

        string signatureData;
        byte[]? privateKeyPkcs8 = null;
        try
        {
            privateKeyPkcs8 = DecryptPrivateKey(signingKey.PrivateKeyEncrypted, verifierId);
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportPkcs8PrivateKey(privateKeyPkcs8, out _);
            var rawSignature = ecdsa.SignData(payloadBytes, HashAlgorithmName.SHA256);
            signatureData = Convert.ToBase64String(rawSignature);
        }
        catch (CryptographicException ex)
        {
            throw new DataStoreException(ex);
        }
        finally
        {
            if (privateKeyPkcs8 is not null)
            {
                CryptographicOperations.ZeroMemory(privateKeyPkcs8);
            }
        }

        var signature = new DigitalSignature
        {
            VerificationId = verificationId,
            SigningKeyId = signingKey.SigningKeyId,
            SignerId = verifierId,
            Algorithm = SigningAlgorithm.EcdsaP256Sha256,
            SignedContentHash = signedContentHash,
            SignedPayload = signedPayload,
            SignatureData = signatureData,
            CertificateInfo = $"KeyVersion={signingKey.KeyVersion};Fingerprint={signingKey.PublicKeyFingerprint}",
            Status = DigitalSignatureStatus.Valid,
            SignedAt = signedAt,
            SigningKey = signingKey,
        };

        _legalVerifications.AddSignature(signature);
        return signature;
    }

    public bool VerifySignature(
        string publicKeyPem,
        string signedPayload,
        string signatureData,
        string? expectedContentHash = null)
    {
        if (string.IsNullOrWhiteSpace(publicKeyPem)
            || string.IsNullOrWhiteSpace(signedPayload)
            || string.IsNullOrWhiteSpace(signatureData))
        {
            return false;
        }

        var payloadBytes = Encoding.UTF8.GetBytes(signedPayload);
        var actualHash = Convert.ToHexStringLower(SHA256.HashData(payloadBytes));
        if (expectedContentHash is not null
            && !string.Equals(actualHash, expectedContentHash, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        byte[] signatureBytes;
        try
        {
            signatureBytes = Convert.FromBase64String(signatureData);
        }
        catch (FormatException)
        {
            return false;
        }

        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportFromPem(publicKeyPem);
            return ecdsa.VerifyData(payloadBytes, signatureBytes, HashAlgorithmName.SHA256);
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException)
        {
            return false;
        }
    }

    private async Task<SigningKey> EnsureActiveSigningKeyAsync(
        int verifierId, DateTime now, CancellationToken ct)
    {
        var existing = await _legalVerifications.GetActiveSigningKeyAsync(verifierId, ct);
        if (existing is not null && (existing.ExpiresAt is null || existing.ExpiresAt > now))
        {
            return existing;
        }

        if (existing is not null)
        {
            existing.Status = SigningKeyStatus.Rotated;
            existing.RevokedAt = now;
            await _tx.SaveChangesAsync(ct);
        }

        var maxVersion = await _legalVerifications.GetMaxSigningKeyVersionAsync(verifierId, ct);

        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var spkiDer = ecdsa.ExportSubjectPublicKeyInfo();
        var publicKeyPem = ecdsa.ExportSubjectPublicKeyInfoPem();
        var fingerprint = Convert.ToHexStringLower(SHA256.HashData(spkiDer));
        var privateKeyPkcs8 = ecdsa.ExportPkcs8PrivateKey();

        var kekVersion = _policies is not null
            ? (int?)(await _policies.GetEncryptionPolicyAsync(ct)).ActiveKekVersion
            : null;
        byte[] encryptedPrivateKey;
        try
        {
            encryptedPrivateKey = _encryption.Encrypt(privateKeyPkcs8, verifierId, KeyEncryptionPurpose, kekVersion);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(privateKeyPkcs8);
        }

        var newKey = new SigningKey
        {
            UserId = verifierId,
            KeyVersion = maxVersion + 1,
            Algorithm = SigningAlgorithm.EcdsaP256Sha256,
            PublicKeyPem = publicKeyPem,
            PublicKeyFingerprint = fingerprint,
            PrivateKeyEncrypted = encryptedPrivateKey,
            Status = SigningKeyStatus.Active,
            CreatedAt = now,
        };

        _legalVerifications.AddSigningKey(newKey);
        await _tx.SaveChangesAsync(ct);
        return newKey;
    }

    private byte[] DecryptPrivateKey(byte[] encrypted, int verifierId)
    {
        try
        {
            return _encryption.Decrypt(encrypted, verifierId, KeyEncryptionPurpose);
        }
        catch (CryptographicException)
        {
            // Compatibility with keys seeded using the legacy "signing-key" purpose.
            return _encryption.Decrypt(encrypted, verifierId, LegacySeedPurpose);
        }
    }
}
