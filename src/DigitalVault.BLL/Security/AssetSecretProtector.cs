using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using DigitalVault.BLL.Interfaces;

namespace DigitalVault.BLL.Security;

/// <summary>
/// Envelope encryption of asset data. Each asset has its own random 256-bit data key (DEK). The DEK is wrapped by the
/// KEK-based <see cref="IEncryptionService"/> (bound to the owner and to the asset) and stored in ENCRYPTION_KEYS; the data is
/// encrypted with AES-256-GCM under the DEK. The associated data (AAD) binds the asset id and key version, plus a purpose, so a
/// payload cannot be moved to another asset or used as another kind of data:
/// secret <c>DV1|asset:{id}|key:{v}</c> (unchanged), instructions <c>...|instructions</c>, document <c>...|doc:{storageKey}</c>.
/// Payload layout: <c>[0]</c> format (1) | <c>[1..13)</c> nonce | <c>[13..29)</c> tag | ciphertext.
/// </summary>
public sealed class AssetSecretProtector
{
    public const string Algorithm = "AES-256-GCM";
    private const byte Format = 1;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int KeySize = 32;

    private readonly IEncryptionService _kek;

    public AssetSecretProtector(IEncryptionService kek)
    {
        _kek = kek;
    }

    public byte[] NewDataKey() => RandomNumberGenerator.GetBytes(KeySize);

    public byte[] WrapDataKey(byte[] dataKey, int ownerId, int assetId, int? kekVersion = null)
        => _kek.Encrypt(dataKey, ownerId, DekPurpose(assetId), kekVersion);

    public byte[] UnwrapDataKey(byte[] wrapped, int ownerId, int assetId)
        => _kek.Decrypt(wrapped, ownerId, DekPurpose(assetId));

    public byte[] Encrypt(byte[] dataKey, int assetId, int keyVersion, ReadOnlySpan<byte> plaintext)
        => EncryptCore(dataKey, Aad(assetId, keyVersion), plaintext);

    /// <exception cref="CryptographicException">Wrong key, wrong asset, or tampered data.</exception>
    public byte[] Decrypt(byte[] dataKey, int assetId, int keyVersion, ReadOnlySpan<byte> payload)
        => DecryptCore(dataKey, Aad(assetId, keyVersion), payload);

    public byte[] EncryptInstructions(byte[] dataKey, int assetId, int keyVersion, ReadOnlySpan<byte> plaintext)
        => EncryptCore(dataKey, Aad(assetId, keyVersion, "instructions"), plaintext);

    /// <exception cref="CryptographicException">Wrong key, wrong asset, or tampered data.</exception>
    public byte[] DecryptInstructions(byte[] dataKey, int assetId, int keyVersion, ReadOnlySpan<byte> payload)
        => DecryptCore(dataKey, Aad(assetId, keyVersion, "instructions"), payload);

    public byte[] EncryptDocument(byte[] dataKey, int assetId, int keyVersion, string storageKey, ReadOnlySpan<byte> plaintext)
        => EncryptCore(dataKey, Aad(assetId, keyVersion, "doc:" + storageKey), plaintext);

    /// <exception cref="CryptographicException">Wrong key, wrong asset or storage key, or tampered data.</exception>
    public byte[] DecryptDocument(byte[] dataKey, int assetId, int keyVersion, string storageKey, ReadOnlySpan<byte> payload)
        => DecryptCore(dataKey, Aad(assetId, keyVersion, "doc:" + storageKey), payload);

    private static byte[] EncryptCore(byte[] dataKey, byte[] aad, ReadOnlySpan<byte> plaintext)
    {
        var payload = new byte[1 + NonceSize + TagSize + plaintext.Length];
        payload[0] = Format;
        var nonce = payload.AsSpan(1, NonceSize);
        var tag = payload.AsSpan(1 + NonceSize, TagSize);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(dataKey, TagSize);
        aes.Encrypt(nonce, plaintext, payload.AsSpan(1 + NonceSize + TagSize), tag, aad);
        return payload;
    }

    private static byte[] DecryptCore(byte[] dataKey, byte[] aad, ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 1 + NonceSize + TagSize || payload[0] != Format)
        {
            throw new CryptographicException("The encrypted value is not in a supported format.");
        }

        var plaintext = new byte[payload.Length - 1 - NonceSize - TagSize];
        using var aes = new AesGcm(dataKey, TagSize);
        aes.Decrypt(payload.Slice(1, NonceSize), payload[(1 + NonceSize + TagSize)..], payload.Slice(1 + NonceSize, TagSize),
            plaintext, aad);
        return plaintext;
    }

    private static string DekPurpose(int assetId) => $"asset-dek:{assetId}";

    private static byte[] Aad(int assetId, int keyVersion, string? purpose = null)
        => Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture,
            $"DV1|asset:{assetId}|key:{keyVersion}{(purpose is null ? string.Empty : "|" + purpose)}"));
}
