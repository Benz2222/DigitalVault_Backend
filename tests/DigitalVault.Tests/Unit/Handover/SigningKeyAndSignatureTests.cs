using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.Integrations;
using DigitalVault.BLL.Rules;
using DigitalVault.BLL.Security;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using Microsoft.Extensions.Options;

namespace DigitalVault.Tests.Unit.Handover;

public sealed class SigningKeyAndSignatureTests
{
    private static EncryptionService CreateEncryption()
    {
        var kek = Convert.ToBase64String(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray());
        return new EncryptionService(Options.Create(new EncryptionOptions
        {
            CurrentKekVersion = 1,
            Keks = new Dictionary<string, string> { ["1"] = kek },
        }));
    }

    [Fact]
    public async Task SignApprovalAsync_CreatesEcdsaP256KeyWithLegalPurpose_AndProducesVerifiableSignature()
    {
        var verifications = new FakeLegalVerificationRepository();
        var encryption = CreateEncryption();
        var tx = new FakeTransactionManager();
        var sut = new SigningKeyService(verifications, encryption, tx);
        var signedAt = new DateTime(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
        var certSha256 = new string('a', 64);

        var signature = await sut.SignApprovalAsync(
            requestId: 10,
            caseNumber: "HC-2026-000010",
            verificationId: 3,
            round: 1,
            deathCertificateSha256: certSha256,
            verifierId: 101,
            signedAt: signedAt);

        var signingKey = Assert.Single(verifications.SigningKeys);
        Assert.Equal(101, signingKey.UserId);
        Assert.Equal(1, signingKey.KeyVersion);
        Assert.Equal(SigningAlgorithm.EcdsaP256Sha256, signingKey.Algorithm);
        Assert.Equal(SigningKeyStatus.Active, signingKey.Status);

        // Verify PublicKeyFingerprint is lowercase SHA-256 hex of SPKI DER
        using var importedPub = ECDsa.Create();
        importedPub.ImportFromPem(signingKey.PublicKeyPem);
        var expectedFingerprint = Convert.ToHexStringLower(SHA256.HashData(importedPub.ExportSubjectPublicKeyInfo()));
        Assert.Equal(expectedFingerprint, signingKey.PublicKeyFingerprint);

        // Verify PrivateKeyEncrypted uses "legal-signing-key" purpose
        var decryptedPkcs8 = encryption.Decrypt(signingKey.PrivateKeyEncrypted, 101, SigningKeyService.KeyEncryptionPurpose);
        Assert.NotEmpty(decryptedPkcs8);

        // Verify canonical SignedPayload and SignedContentHash
        using var doc = JsonDocument.Parse(signature.SignedPayload);
        Assert.Equal(10, doc.RootElement.GetProperty("requestId").GetInt32());
        Assert.Equal("HC-2026-000010", doc.RootElement.GetProperty("caseNumber").GetString());
        Assert.Equal(3, doc.RootElement.GetProperty("verificationId").GetInt32());
        Assert.Equal(1, doc.RootElement.GetProperty("round").GetInt32());
        Assert.Equal(certSha256, doc.RootElement.GetProperty("deathCertificateSha256").GetString());
        Assert.Equal(101, doc.RootElement.GetProperty("verifierId").GetInt32());
        Assert.Equal(
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(signature.SignedPayload))),
            signature.SignedContentHash);

        // Verify signature directly with PublicKeyPem
        Assert.Equal(DigitalSignatureStatus.Valid, signature.Status);
        Assert.True(sut.VerifySignature(signingKey.PublicKeyPem, signature.SignedPayload, signature.SignatureData, signature.SignedContentHash));
        Assert.False(sut.VerifySignature(signingKey.PublicKeyPem, signature.SignedPayload + "tamper", signature.SignatureData));
        Assert.False(sut.VerifySignature(signingKey.PublicKeyPem, signature.SignedPayload, signature.SignatureData, new string('0', 64)));
    }

    [Fact]
    public async Task SignApprovalAsync_WithoutDeathCertificate_SerializesNullCertHashAndProducesValidSignature()
    {
        var verifications = new FakeLegalVerificationRepository();
        var encryption = CreateEncryption();
        var tx = new FakeTransactionManager();
        var sut = new SigningKeyService(verifications, encryption, tx);
        var signedAt = new DateTime(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);

        var signature = await sut.SignApprovalAsync(
            requestId: 11,
            caseNumber: "HC-2026-000011",
            verificationId: 4,
            round: 1,
            deathCertificateSha256: null,
            verifierId: 101,
            signedAt: signedAt);

        var signingKey = Assert.Single(verifications.SigningKeys);
        using var doc = JsonDocument.Parse(signature.SignedPayload);
        Assert.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("deathCertificateSha256").ValueKind);
        Assert.True(sut.VerifySignature(signingKey.PublicKeyPem, signature.SignedPayload, signature.SignatureData, signature.SignedContentHash));
    }

    [Fact]
    public async Task SignApprovalAsync_RotatesExpiredKey_IncrementingKeyVersion()
    {
        var verifications = new FakeLegalVerificationRepository();
        var encryption = CreateEncryption();
        var tx = new FakeTransactionManager();
        var clock = new FakeClock();

        using (var oldEcdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256))
        {
            var pkcs8 = oldEcdsa.ExportPkcs8PrivateKey();
            verifications.AddSigningKey(new SigningKey
            {
                UserId = 101,
                KeyVersion = 2,
                Algorithm = SigningAlgorithm.EcdsaP256Sha256,
                PublicKeyPem = oldEcdsa.ExportSubjectPublicKeyInfoPem(),
                PublicKeyFingerprint = Convert.ToHexStringLower(SHA256.HashData(oldEcdsa.ExportSubjectPublicKeyInfo())),
                PrivateKeyEncrypted = encryption.Encrypt(pkcs8, 101, SigningKeyService.KeyEncryptionPurpose),
                Status = SigningKeyStatus.Active,
                ExpiresAt = clock.UtcNow.AddMinutes(-5),
            });
        }

        var sut = new SigningKeyService(verifications, encryption, tx);
        var signature = await sut.SignApprovalAsync(11, "HC-2026-000011", 4, 1, new string('b', 64), 101, clock.UtcNow);

        Assert.Equal(2, verifications.SigningKeys.Count);
        Assert.Equal(SigningKeyStatus.Rotated, verifications.SigningKeys[0].Status);
        Assert.Equal(SigningKeyStatus.Active, verifications.SigningKeys[1].Status);
        Assert.Equal(3, verifications.SigningKeys[1].KeyVersion);
        Assert.Equal(verifications.SigningKeys[1].SigningKeyId, signature.SigningKeyId);
        Assert.True(sut.VerifySignature(verifications.SigningKeys[1].PublicKeyPem, signature.SignedPayload, signature.SignatureData));
    }

    [Fact]
    public async Task SignApprovalAsync_SupportsLegacySeededSigningKeyPurpose()
    {
        var verifications = new FakeLegalVerificationRepository();
        var encryption = CreateEncryption();
        var tx = new FakeTransactionManager();
        var clock = new FakeClock();

        using (var seeded = ECDsa.Create(ECCurve.NamedCurves.nistP256))
        {
            var pkcs8 = seeded.ExportPkcs8PrivateKey();
            verifications.AddSigningKey(new SigningKey
            {
                UserId = 101,
                KeyVersion = 1,
                Algorithm = SigningAlgorithm.EcdsaP256Sha256,
                PublicKeyPem = seeded.ExportSubjectPublicKeyInfoPem(),
                PublicKeyFingerprint = Convert.ToHexStringLower(SHA256.HashData(seeded.ExportSubjectPublicKeyInfo())),
                PrivateKeyEncrypted = encryption.Encrypt(pkcs8, 101, "signing-key"),
                Status = SigningKeyStatus.Active,
            });
        }

        var sut = new SigningKeyService(verifications, encryption, tx);
        var signature = await sut.SignApprovalAsync(12, "HC-2026-000012", 5, 1, new string('c', 64), 101, clock.UtcNow);

        Assert.Single(verifications.SigningKeys);
        Assert.True(sut.VerifySignature(verifications.SigningKeys[0].PublicKeyPem, signature.SignedPayload, signature.SignatureData));
    }

    [Fact]
    public async Task MockSignatureService_ReturnsDeterministicValidOrInvalidResult()
    {
        var clock = new FakeClock();
        var sut = new MockSignatureService(clock);
        var pdfBytes = "%PDF-1.7\ncertificate-data"u8.ToArray();
        var sha = FileValidationRules.ComputeSha256Hex(pdfBytes);

        var valid1 = await sut.VerifyDocumentSignatureAsync(pdfBytes, "cert.pdf", "application/pdf", sha, "DeathCertificate");
        var valid2 = await sut.VerifyDocumentSignatureAsync(pdfBytes, "cert.pdf", "application/pdf", sha, "DeathCertificate");

        Assert.True(valid1.Valid);
        Assert.Equal(valid1, valid2);
        Assert.Equal(clock.UtcNow, valid1.VerifiedAt);
        Assert.Equal(MockSignatureService.ProviderName, valid1.Provider);
        Assert.Equal(MockSignatureService.DefaultAlgorithm, valid1.Algorithm);

        var tampered = await sut.VerifyDocumentSignatureAsync(pdfBytes, "cert.pdf", "application/pdf", new string('f', 64), "DeathCertificate");
        Assert.False(tampered.Valid);

        var badMagic = await sut.VerifyDocumentSignatureAsync("NOT-A-PDF"u8.ToArray(), "cert.pdf", "application/pdf", FileValidationRules.ComputeSha256Hex("NOT-A-PDF"u8), "DeathCertificate");
        Assert.False(badMagic.Valid);
    }
}
