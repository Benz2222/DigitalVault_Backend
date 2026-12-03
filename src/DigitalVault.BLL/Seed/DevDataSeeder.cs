using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Security;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;

namespace DigitalVault.BLL.Seed;

/// <summary>
/// Idempotent development data seeder creating 9 sample accounts, ECDSA P-256 signing keys,
/// 3 vaults (Active, Draft, Overdue Proof-of-Life), assets, encryption keys, 100% beneficiary allocations,
/// and executor assignments.
/// </summary>
public sealed class DevDataSeeder : IDevDataSeeder
{
    private const string DevPassword = "DigitalVault-Dev-Seed-2026!";

    private readonly IUserRepository _users;
    private readonly IVaultRepository _vaults;
    private readonly IExecutorAssignmentRepository _executorAssignments;
    private readonly ILegalVerificationRepository _legalVerifications;
    private readonly IProofOfLifeRepository _proofOfLife;
    private readonly IPasswordService _passwords;
    private readonly IEncryptionService _encryption;
    private readonly ITransactionManager _tx;
    private readonly IClock _clock;

    public DevDataSeeder(
        IUserRepository users,
        IVaultRepository vaults,
        IExecutorAssignmentRepository executorAssignments,
        ILegalVerificationRepository legalVerifications,
        IProofOfLifeRepository proofOfLife,
        IPasswordService passwords,
        IEncryptionService encryption,
        ITransactionManager tx,
        IClock clock)
    {
        _users = users;
        _vaults = vaults;
        _executorAssignments = executorAssignments;
        _legalVerifications = legalVerifications;
        _proofOfLife = proofOfLife;
        _passwords = passwords;
        _encryption = encryption;
        _tx = tx;
        _clock = clock;
    }

    public async Task SeedAsync(CancellationToken ct = default)
    {
        var passwordHash = _passwords.Hash(DevPassword);

        await _tx.ExecuteAsync(async token =>
        {
            var now = _clock.UtcNow;

            var admin = await EnsureUserAsync("admin@digitalvault.dev", "System Admin", RoleNames.Admin, passwordHash, token);
            var owner1 = await EnsureUserAsync("owner1@digitalvault.dev", "Nguyen Van An", RoleNames.Owner, passwordHash, token);
            var owner2 = await EnsureUserAsync("owner2@digitalvault.dev", "Tran Thi Binh", RoleNames.Owner, passwordHash, token);
            var executor1 = await EnsureUserAsync("executor1@digitalvault.dev", "Le Hoang Cuong", RoleNames.Executor, passwordHash, token);
            var executor2 = await EnsureUserAsync("executor2@digitalvault.dev", "Pham Minh Duc", RoleNames.Executor, passwordHash, token);
            var verifier1 = await EnsureUserAsync("verifier1@digitalvault.dev", "Vo Thi Lan", RoleNames.LegalVerifier, passwordHash, token);
            var verifier2 = await EnsureUserAsync("verifier2@digitalvault.dev", "Do Quang Minh", RoleNames.LegalVerifier, passwordHash, token);
            var beneficiary1 = await EnsureUserAsync("beneficiary1@digitalvault.dev", "Hoang Gia Huy", RoleNames.Beneficiary, passwordHash, token);
            var beneficiary2 = await EnsureUserAsync("beneficiary2@digitalvault.dev", "Bui Thanh Thao", RoleNames.Beneficiary, passwordHash, token);

            _ = admin; // retained for admin dev login

            await _tx.SaveChangesAsync(token);

            await EnsureSigningKeyAsync(verifier1.UserId, token);
            await EnsureSigningKeyAsync(verifier2.UserId, token);

            await EnsureProofOfLifeAsync(
                owner1.UserId,
                frequencyDays: 90,
                gracePeriodDays: 30,
                lastPingAt: now,
                nextPingDue: now.AddDays(90),
                status: ProofOfLifeStatus.Active,
                missedCount: 0,
                token);

            await EnsureProofOfLifeAsync(
                owner2.UserId,
                frequencyDays: 90,
                gracePeriodDays: 30,
                lastPingAt: now.AddDays(-130),
                nextPingDue: now.AddDays(-40),
                status: ProofOfLifeStatus.Warning,
                missedCount: 1,
                token);

            // 1. Active Vault (owner1) with 60% + 40% = 100% allocation and Active executor1
            await EnsureVaultAsync(
                ownerId: owner1.UserId,
                vaultName: "Owner1 Primary Vault",
                description: "Seeded active vault with encrypted crypto wallet asset and full 100% beneficiary allocation.",
                status: VaultStatus.Active,
                assetName: "Primary Hardware Wallet Backup",
                assetType: "CryptoWallet",
                samplePayloadJson: """{"wallet":"Hardware Seed","network":"Bitcoin","note":"Seed phrase stored in safe."}""",
                sampleInstructions: "Verify death certificate and release recovery details to beneficiaries.",
                allocations: [(beneficiary1.UserId, 60.00m), (beneficiary2.UserId, 40.00m)],
                executorId: executor1.UserId,
                assignedAt: now.AddDays(-10),
                token);

            // 2. Draft Vault (owner1) with 100% allocation, ready to activate / assign executor
            await EnsureVaultAsync(
                ownerId: owner1.UserId,
                vaultName: "Owner1 Draft Vault",
                description: "Seeded draft vault ready for activation and executor assignment.",
                status: VaultStatus.Draft,
                assetName: "Cloud Password Manager Master",
                assetType: "Account",
                samplePayloadJson: """{"provider":"VaultPass","username":"owner1@digitalvault.dev","recoveryKey":"DEV-RECOVERY-KEY-002"}""",
                sampleInstructions: "Transfer master vault access after legal approval.",
                allocations: [(beneficiary1.UserId, 100.00m)],
                executorId: null,
                assignedAt: now,
                token);

            // 3. Active Vault with Overdue ProofOfLife (owner2) and Active executor2
            await EnsureVaultAsync(
                ownerId: owner2.UserId,
                vaultName: "Owner2 Overdue POL Vault",
                description: "Seeded active vault whose owner Proof-of-Life has passed the 30-day grace period.",
                status: VaultStatus.Active,
                assetName: "Domain Registrar & Hosting",
                assetType: "Account",
                samplePayloadJson: """{"registrar":"ExampleDomains","account":"owner2-biz","authCode":"DEV-DOMAIN-9981"}""",
                sampleInstructions: "Coordinate domain renewal and handover to beneficiary2.",
                allocations: [(beneficiary2.UserId, 100.00m)],
                executorId: executor2.UserId,
                assignedAt: now.AddDays(-100),
                token);
        }, ct: ct);
    }

    private async Task<User> EnsureUserAsync(
        string email,
        string fullName,
        string roleName,
        string passwordHash,
        CancellationToken ct)
    {
        var normalized = EmailNormalizer.Normalize(email);
        var existing = await _users.GetByEmailForLoginAsync(normalized, ct);
        if (existing is not null)
        {
            return existing;
        }

        var role = await _users.GetRoleByNameAsync(roleName, ct)
            ?? throw new InvalidOperationException($"Role '{roleName}' is not seeded.");

        var user = new User
        {
            FullName = fullName,
            Email = normalized,
            Status = UserStatus.Active,
            SecurityStamp = Guid.NewGuid(),
            Authentication = new Authentication
            {
                PasswordHash = passwordHash,
                FailedLoginCount = 0,
            },
        };
        user.Roles.Add(role);
        _users.Add(user);
        return user;
    }

    private async Task EnsureSigningKeyAsync(int verifierUserId, CancellationToken ct)
    {
        if (await _legalVerifications.GetActiveSigningKeyAsync(verifierUserId, ct) is not null)
        {
            return;
        }

        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var spkiDer = ecdsa.ExportSubjectPublicKeyInfo();
        var publicKeyPem = ecdsa.ExportSubjectPublicKeyInfoPem();
        var fingerprint = Convert.ToHexStringLower(SHA256.HashData(spkiDer));
        var privateKeyPkcs8 = ecdsa.ExportPkcs8PrivateKey();

        try
        {
            var encryptedPrivateKey = _encryption.Encrypt(privateKeyPkcs8, verifierUserId, SigningKeyService.KeyEncryptionPurpose);
            _legalVerifications.AddSigningKey(new SigningKey
            {
                UserId = verifierUserId,
                KeyVersion = 1,
                Algorithm = SigningAlgorithm.EcdsaP256Sha256,
                PublicKeyPem = publicKeyPem,
                PublicKeyFingerprint = fingerprint,
                PrivateKeyEncrypted = encryptedPrivateKey,
                Status = SigningKeyStatus.Active,
            });
        }
        finally
        {
            Array.Clear(privateKeyPkcs8);
        }
    }

    private async Task EnsureProofOfLifeAsync(
        int userId,
        int frequencyDays,
        int gracePeriodDays,
        DateTime lastPingAt,
        DateTime nextPingDue,
        ProofOfLifeStatus status,
        int missedCount,
        CancellationToken ct)
    {
        if (await _proofOfLife.GetByUserIdAsync(userId, ct) is not null)
        {
            return;
        }

        _proofOfLife.Add(new ProofOfLife
        {
            UserId = userId,
            FrequencyDays = frequencyDays,
            GracePeriodDays = gracePeriodDays,
            LastPingAt = lastPingAt,
            NextPingDue = nextPingDue,
            Status = status,
            MissedCount = missedCount,
        });
    }

    private async Task EnsureVaultAsync(
        int ownerId,
        string vaultName,
        string description,
        VaultStatus status,
        string assetName,
        string assetType,
        string samplePayloadJson,
        string sampleInstructions,
        IReadOnlyList<(int BeneficiaryId, decimal Allocation)> allocations,
        int? executorId,
        DateTime assignedAt,
        CancellationToken ct)
    {
        if (await _vaults.GetOwnedByNameAsync(ownerId, vaultName, ct) is not null)
        {
            return;
        }

        var vault = new Vault
        {
            OwnerId = ownerId,
            VaultName = vaultName,
            Description = description,
            Status = status,
            HandoverInstructionsEncrypted = _encryption.Encrypt(
                Encoding.UTF8.GetBytes(sampleInstructions),
                ownerId,
                "vault-handover-instructions"),
        };
        _vaults.Add(vault);
        await _tx.SaveChangesAsync(ct);

        var dek = RandomNumberGenerator.GetBytes(32);
        try
        {
            var asset = new DigitalAsset
            {
                VaultId = vault.VaultId,
                AssetName = assetName,
                AssetType = assetType,
                Description = $"Seeded sample {assetType} asset.",
                Status = AssetStatus.Active,
                EncryptedPayload = EncryptWithDek(Encoding.UTF8.GetBytes(samplePayloadJson), dek, keyVersion: 1),
                HandoverInstructionsEncrypted = EncryptWithDek(Encoding.UTF8.GetBytes(sampleInstructions), dek, keyVersion: 1),
            };
            _vaults.AddAsset(asset);
            await _tx.SaveChangesAsync(ct);

            var wrappedDek = _encryption.Encrypt(dek, ownerId, $"asset-dek:{asset.AssetId}:v1");
            _vaults.AddEncryptionKey(new EncryptionKey
            {
                AssetId = asset.AssetId,
                EncryptedKey = wrappedDek,
                Algorithm = "AES-256-GCM",
                KeyVersion = 1,
                Status = "Active",
            });

            foreach (var (beneficiaryId, allocation) in allocations)
            {
                _vaults.AddBeneficiaryAssignment(new BeneficiaryAssignment
                {
                    AssetId = asset.AssetId,
                    BeneficiaryId = beneficiaryId,
                    Allocation = allocation,
                    Status = BeneficiaryAssignmentStatus.Active,
                });
            }

            if (executorId.HasValue)
            {
                _executorAssignments.Add(new ExecutorAssignment
                {
                    VaultId = vault.VaultId,
                    ExecutorId = executorId.Value,
                    Status = ExecutorAssignmentStatus.Active,
                    AssignmentMethod = ExecutorAssignmentMethod.OwnerNominated,
                    AssignedByUserId = ownerId,
                    AssignedAt = assignedAt,
                    RespondedAt = assignedAt,
                });
            }
        }
        finally
        {
            Array.Clear(dek);
        }
    }

    /// <summary>Envelope format: formatVersion(1) | keyVersion(4) | nonce(12) | tag(16) | ciphertext.</summary>
    private static byte[] EncryptWithDek(ReadOnlySpan<byte> plaintext, byte[] dek, int keyVersion)
    {
        const byte formatVersion = 1;
        const int nonceSize = 12;
        const int tagSize = 16;
        const int headerSize = 1 + 4;

        var envelope = new byte[headerSize + nonceSize + tagSize + plaintext.Length];
        envelope[0] = formatVersion;
        BinaryPrimitives.WriteInt32BigEndian(envelope.AsSpan(1, 4), keyVersion);

        var nonce = envelope.AsSpan(headerSize, nonceSize);
        var tag = envelope.AsSpan(headerSize + nonceSize, tagSize);
        var ciphertext = envelope.AsSpan(headerSize + nonceSize + tagSize);
        RandomNumberGenerator.Fill(nonce);

        using var aes = new AesGcm(dek, tagSize);
        aes.Encrypt(nonce, plaintext, ciphertext, tag, envelope.AsSpan(0, headerSize));
        return envelope;
    }
}
