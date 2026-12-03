using System.Security.Cryptography;
using System.Text;
using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Security;
using DigitalVault.BLL.Services.Vaults;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.Extensions.Options;

namespace DigitalVault.Tests.Unit;

public sealed class VaultAssetSecurityUnitTests
{
    private static EncryptionService CreateKekService()
    {
        var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        return new EncryptionService(Options.Create(new EncryptionOptions
        {
            Keks = new Dictionary<string, string> { ["1"] = key },
            CurrentKekVersion = 1,
        }));
    }

    private sealed class FakeAssetRepository : IAssetRepository
    {
        public EncryptionKey? ActiveKey { get; set; }
        public List<EncryptionKey> AddedKeys { get; } = [];

        public Task<EncryptionKey?> GetActiveKeyAsync(int assetId, CancellationToken ct = default)
            => Task.FromResult(ActiveKey is not null && ActiveKey.AssetId == assetId ? ActiveKey : null);

        public void AddKey(EncryptionKey key)
        {
            AddedKeys.Add(key);
            ActiveKey = key;
        }

        public Task<PagedRows<AssetListItem>> GetPageAsync(int vaultId, int ownerId, int page, int pageSize, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<AssetListItem?> GetOwnedAsync(int vaultId, int assetId, int ownerId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<byte[]?> GetHandoverInstructionsAsync(int vaultId, int assetId, int ownerId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<AllocationRow>> GetActiveAllocationsAsync(int assetId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<DigitalAsset?> GetOwnedForUpdateAsync(int vaultId, int assetId, int ownerId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<List<DigitalAsset>> GetActiveInVaultForUpdateAsync(int vaultId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<AssetNameRow>> GetActiveNamesAsync(int vaultId, int ownerId, CancellationToken ct = default) => throw new NotImplementedException();
        public void Add(DigitalAsset asset) => throw new NotImplementedException();
        public void Touch(DigitalAsset asset) => throw new NotImplementedException();
    }

    // ---------------- AssetSecretProtector ----------------

    [Fact]
    public void Given_SecretAndInstructionsAndDocument_When_EncryptDecrypt_Then_RoundTripsAndFormatIsValid()
    {
        var protector = new AssetSecretProtector(CreateKekService());
        var dek = protector.NewDataKey();
        Assert.Equal(32, dek.Length);

        var plain = Encoding.UTF8.GetBytes("{\"password\":\"hunter2\"}");
        var secretCipher = protector.Encrypt(dek, assetId: 10, keyVersion: 1, plain);
        var instrCipher = protector.EncryptInstructions(dek, assetId: 10, keyVersion: 1, plain);
        var docCipher = protector.EncryptDocument(dek, assetId: 10, keyVersion: 1, storageKey: "abc123", plain);

        Assert.Equal(1 + 12 + 16 + plain.Length, secretCipher.Length);
        Assert.Equal(1, secretCipher[0]);
        Assert.False(secretCipher.AsSpan(29).SequenceEqual(plain));

        Assert.Equal(plain, protector.Decrypt(dek, 10, 1, secretCipher));
        Assert.Equal(plain, protector.DecryptInstructions(dek, 10, 1, instrCipher));
        Assert.Equal(plain, protector.DecryptDocument(dek, 10, 1, "abc123", docCipher));
    }

    [Fact]
    public void Given_SamePlaintext_When_EncryptedTwice_Then_DifferentNonceAndCiphertext()
    {
        var protector = new AssetSecretProtector(CreateKekService());
        var dek = protector.NewDataKey();
        var plain = Encoding.UTF8.GetBytes("same-secret");

        var a = protector.Encrypt(dek, 5, 1, plain);
        var b = protector.Encrypt(dek, 5, 1, plain);

        Assert.False(a.AsSpan(1, 12).SequenceEqual(b.AsSpan(1, 12)));
        Assert.NotEqual(a, b);
    }

    [Fact]
    public void Given_Ciphertext_When_DecryptedWithWrongPurposeAssetVersionOrStorageKey_Then_CryptographicException()
    {
        var protector = new AssetSecretProtector(CreateKekService());
        var dek = protector.NewDataKey();
        var plain = Encoding.UTF8.GetBytes("sensitive");

        var secret = protector.Encrypt(dek, 10, 1, plain);
        var instr = protector.EncryptInstructions(dek, 10, 1, plain);
        var doc = protector.EncryptDocument(dek, 10, 1, "key-a", plain);

        // Cross-purpose AAD isolation
        Assert.ThrowsAny<CryptographicException>(() => protector.DecryptInstructions(dek, 10, 1, secret));
        Assert.ThrowsAny<CryptographicException>(() => protector.DecryptDocument(dek, 10, 1, "key-a", secret));
        Assert.ThrowsAny<CryptographicException>(() => protector.Decrypt(dek, 10, 1, instr));
        Assert.ThrowsAny<CryptographicException>(() => protector.Decrypt(dek, 10, 1, doc));

        // Cross-asset / cross-version / cross-storageKey AAD isolation
        Assert.ThrowsAny<CryptographicException>(() => protector.Decrypt(dek, 11, 1, secret));
        Assert.ThrowsAny<CryptographicException>(() => protector.Decrypt(dek, 10, 2, secret));
        Assert.ThrowsAny<CryptographicException>(() => protector.DecryptDocument(dek, 10, 1, "key-b", doc));
    }

    [Theory]
    [InlineData(0)]   // format byte
    [InlineData(3)]   // nonce
    [InlineData(16)]  // tag
    [InlineData(30)]  // ciphertext
    public void Given_TamperedOrTruncatedPayload_When_Decrypt_Then_CryptographicException(int index)
    {
        var protector = new AssetSecretProtector(CreateKekService());
        var dek = protector.NewDataKey();
        var cipher = protector.Encrypt(dek, 1, 1, Encoding.UTF8.GetBytes("payload"));
        cipher[index] ^= 0xFF;

        Assert.ThrowsAny<CryptographicException>(() => protector.Decrypt(dek, 1, 1, cipher));
        Assert.ThrowsAny<CryptographicException>(() => protector.Decrypt(dek, 1, 1, []));
        Assert.ThrowsAny<CryptographicException>(() => protector.Decrypt(dek, 1, 1, new byte[20]));
    }

    [Fact]
    public void Given_WrappedDataKey_When_UnwrapWithWrongOwnerOrAsset_Then_CryptographicException()
    {
        var protector = new AssetSecretProtector(CreateKekService());
        var dek = protector.NewDataKey();
        var wrapped = protector.WrapDataKey(dek, ownerId: 7, assetId: 99);

        Assert.Equal(dek, protector.UnwrapDataKey(wrapped, ownerId: 7, assetId: 99));
        Assert.ThrowsAny<CryptographicException>(() => protector.UnwrapDataKey(wrapped, ownerId: 8, assetId: 99));
        Assert.ThrowsAny<CryptographicException>(() => protector.UnwrapDataKey(wrapped, ownerId: 7, assetId: 100));
    }

    // ---------------- AssetKeyProvider ----------------

    [Fact]
    public async Task Given_AssetKeyProvider_When_GetOrCreateAndFind_Then_CreatesOnceAndReuses()
    {
        var repo = new FakeAssetRepository();
        var protector = new AssetSecretProtector(CreateKekService());
        var sut = new AssetKeyProvider(repo, protector);

        Assert.Null(await sut.FindAsync(assetId: 50, ownerId: 3, CancellationToken.None));

        var created = await sut.GetOrCreateAsync(assetId: 50, ownerId: 3, CancellationToken.None);
        Assert.Equal(1, created.Version);
        Assert.Equal(32, created.Key.Length);
        var stored = Assert.Single(repo.AddedKeys);
        Assert.Equal("AES-256-GCM", stored.Algorithm);
        Assert.Equal("Active", stored.Status);
        Assert.NotEqual(created.Key, stored.EncryptedKey);

        var reused = await sut.GetOrCreateAsync(assetId: 50, ownerId: 3, CancellationToken.None);
        Assert.Equal(created.Key, reused.Key);
        Assert.Single(repo.AddedKeys);
    }

    // ---------------- Vault / Asset / Allocation / HandoverInstruction Rules ----------------

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("Valid", true)]
    public void Given_VaultAndAssetNames_When_Validate_Then_RequiredAndMax100(string? name, bool ok)
    {
        Assert.Equal(ok, VaultRules.NameError(name) is null);
        Assert.Equal(ok, AssetRules.NameError(name) is null);
    }

    [Fact]
    public void Given_BoundaryLengths_When_ValidateVaultAssetAndInstructions_Then_Enforced()
    {
        Assert.Null(VaultRules.NameError(" " + new string('a', 100) + " "));
        Assert.NotNull(VaultRules.NameError(new string('a', 101)));
        Assert.Null(VaultRules.DescriptionError(null));
        Assert.Null(VaultRules.DescriptionError(new string('d', 500)));
        Assert.NotNull(VaultRules.DescriptionError(new string('d', 501)));

        Assert.Null(AssetRules.NameError(new string('a', 100)));
        Assert.NotNull(AssetRules.NameError(new string('a', 101)));
        Assert.Null(AssetRules.DescriptionError(new string('d', 1000)));
        Assert.NotNull(AssetRules.DescriptionError(new string('d', 1001)));

        Assert.True(HandoverInstructionRules.IsEmpty(null));
        Assert.True(HandoverInstructionRules.IsEmpty("   \t "));
        Assert.False(HandoverInstructionRules.IsEmpty("note"));
        Assert.Null(HandoverInstructionRules.InstructionsError(new string('i', 4000)));
        Assert.NotNull(HandoverInstructionRules.InstructionsError(new string('i', 4001)));
    }

    [Theory]
    [InlineData("bankaccount", "BankAccount")]
    [InlineData(" Cryptocurrency ", "Cryptocurrency")]
    [InlineData("EmailAccount", "EmailAccount")]
    [InlineData("SocialMedia", "SocialMedia")]
    [InlineData("CloudStorage", "CloudStorage")]
    [InlineData("Credential", "Credential")]
    [InlineData("Document", "Document")]
    [InlineData("Other", "Other")]
    [InlineData("Unknown", null)]
    [InlineData(null, null)]
    public void Given_AssetCategory_When_Normalize_Then_CanonicalOrNull(string? input, string? expected)
        => Assert.Equal(expected, AssetRules.NormalizeCategory(input));

    [Fact]
    public void Given_AssetSecret_When_Validate_Then_EnforcesLimitsAndNeverEchoesSecretContent()
    {
        Assert.Empty(AssetRules.SecretErrors(null));
        Assert.Empty(AssetRules.SecretErrors(new Dictionary<string, string>()));

        var maxOk = Enumerable.Range(1, 20).ToDictionary(i => $"k{i}", _ => new string('v', 4000));
        Assert.Empty(AssetRules.SecretErrors(maxOk));

        var tooMany = Enumerable.Range(1, 21).ToDictionary(i => $"k{i}", _ => "v");
        Assert.NotEmpty(AssetRules.SecretErrors(tooMany));

        var badKey = new Dictionary<string, string> { ["SUPER_SECRET_KEY_" + new string('x', 40)] = "SUPER_SECRET_VALUE" };
        var keyErrors = AssetRules.SecretErrors(badKey);
        Assert.NotEmpty(keyErrors);
        Assert.DoesNotContain("SUPER_SECRET", string.Join(" ", keyErrors));

        var blankKey = new Dictionary<string, string> { ["   "] = "val" };
        Assert.NotEmpty(AssetRules.SecretErrors(blankKey));

        var nullVal = new Dictionary<string, string> { ["k"] = null! };
        Assert.NotEmpty(AssetRules.SecretErrors(nullVal));

        var longVal = new Dictionary<string, string> { ["k"] = "TOPSECRET-" + new string('z', 4000) };
        var valErrors = AssetRules.SecretErrors(longVal);
        Assert.NotEmpty(valErrors);
        Assert.DoesNotContain("TOPSECRET", string.Join(" ", valErrors));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(-5, false)]
    [InlineData(100.01, false)]
    [InlineData(10.123, false)]
    [InlineData(0.01, true)]
    [InlineData(33.33, true)]
    [InlineData(100, true)]
    public void Given_AllocationPercentage_When_Validate_Then_BoundsAndTwoDecimals(decimal pct, bool ok)
        => Assert.Equal(ok, AllocationRules.PercentageError(pct) is null);

    // ---------------- DocumentRules ----------------

    [Theory]
    [InlineData("Will", AssetDocumentType.Will)]
    [InlineData(" ownershipproof ", AssetDocumentType.OwnershipProof)]
    [InlineData("OTHER", AssetDocumentType.Other)]
    [InlineData("0", null)]
    [InlineData("1", null)]
    [InlineData("OtherType", null)]
    [InlineData(null, null)]
    public void Given_DocumentType_When_Parse_Then_ExactNameOnly(string? input, AssetDocumentType? expected)
        => Assert.Equal(expected, DocumentRules.ParseType(input));

    [Theory]
    [InlineData("../../etc/passwd.pdf", "passwd.pdf")]
    [InlineData(@"C:\fakepath\my<doc>:1?.png", "my_doc__1_.png")]
    [InlineData("ab\u202Ecd\0.txt", "abcd.txt")]
    [InlineData(".pdf", "document.pdf")]
    [InlineData("...pdf", "document.pdf")]
    [InlineData("", "document")]
    [InlineData(null, "document")]
    public void Given_UnsafeFileName_When_Sanitize_Then_SafeNamePreservesExtension(string? input, string expected)
        => Assert.Equal(expected, DocumentRules.SanitizeFileName(input));

    [Fact]
    public void Given_VeryLongFileName_When_Sanitize_Then_BoundedTo255KeepingExtension()
    {
        var input = new string('a', 300) + ".pdf";
        var clean = DocumentRules.SanitizeFileName(input);
        Assert.Equal(255, clean.Length);
        Assert.EndsWith(".pdf", clean);
    }

    [Fact]
    public void Given_ValidAndSpoofedFiles_When_DetectContentType_Then_MagicBytesAndExtensionChecked()
    {
        Assert.Equal("application/pdf", DocumentRules.DetectContentType("doc.pdf", "%PDF-1.7\n"u8));
        Assert.Equal("image/png", DocumentRules.DetectContentType("img.png", [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00]));
        Assert.Equal("image/jpeg", DocumentRules.DetectContentType("photo.jpg", [0xFF, 0xD8, 0xFF, 0xE0]));
        Assert.Equal("image/jpeg", DocumentRules.DetectContentType("photo.JPEG", [0xFF, 0xD8, 0xFF, 0xE1]));
        Assert.Equal("text/plain", DocumentRules.DetectContentType("notes.txt", "Xin chào UTF-8!"u8));

        // Mismatched magic bytes or disallowed extensions or invalid text
        Assert.Throws<UnsupportedMediaTypeException>(() => DocumentRules.DetectContentType("fake.pdf", [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]));
        Assert.Throws<UnsupportedMediaTypeException>(() => DocumentRules.DetectContentType("fake.png", "%PDF-1.7"u8));
        Assert.Throws<UnsupportedMediaTypeException>(() => DocumentRules.DetectContentType("fake.jpg", "not jpeg"u8));
        Assert.Throws<UnsupportedMediaTypeException>(() => DocumentRules.DetectContentType("nul.txt", [0x41, 0x00, 0x42]));
        Assert.Throws<UnsupportedMediaTypeException>(() => DocumentRules.DetectContentType("badutf8.txt", [0xFF, 0xFE, 0x00]));
        Assert.Throws<UnsupportedMediaTypeException>(() => DocumentRules.DetectContentType("run.exe", "MZ"u8));
        Assert.Throws<UnsupportedMediaTypeException>(() => DocumentRules.DetectContentType("page.html", "<html>"u8));
    }

    [Fact]
    public void Given_Bytes_When_Sha256Hex_Then_LowercaseKnownDigest()
    {
        var hex = DocumentRules.Sha256Hex("abc"u8);
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", hex);
    }
}
