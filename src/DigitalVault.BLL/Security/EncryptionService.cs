using System.Security.Cryptography;
using System.Text;
using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.Interfaces;
using Microsoft.Extensions.Options;

namespace DigitalVault.BLL.Security;

/// <summary>
/// AES-256-GCM under a versioned key-encryption key (KEK), used for small secrets such as TOTP seeds.
/// <para>
/// Envelope (one <c>byte[]</c>): <c>[0]</c> format version (1) | <c>[1]</c> KEK version (1-255) | <c>[2..14)</c> random 96-bit
/// nonce | <c>[14..30)</c> 128-bit GCM tag | <c>[30..)</c> ciphertext (same length as the plaintext).
/// Associated data = format byte, KEK version byte and UTF-8 <c>"DV1|user:{userId}|{purpose}"</c>, so an envelope cannot be
/// moved to another user or purpose, and a changed header fails authentication.
/// </para>
/// Decryption failures throw <see cref="CryptographicException"/> and never include key or plaintext data.
/// </summary>
public sealed class EncryptionService : IEncryptionService
{
    public const byte FormatVersion = 1;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int HeaderSize = 2;

    private readonly Dictionary<int, byte[]> _keks;
    private readonly int _currentVersion;

    public EncryptionService(IOptions<EncryptionOptions> options)
    {
        var value = options.Value;
        _keks = new Dictionary<int, byte[]>();
        foreach (var (version, key) in value.Keks)
        {
            if (int.TryParse(version, out var v) && v is >= 1 and <= 255
                && EncryptionOptionsValidator.TryDecode(key, out var bytes) && bytes.Length == EncryptionOptions.KeyBytes)
            {
                _keks[v] = bytes;
            }
        }

        _currentVersion = value.CurrentKekVersion;
        if (!_keks.ContainsKey(_currentVersion))
        {
            throw new InvalidOperationException("The current encryption key version is not configured.");
        }
    }

    public bool HasKeyVersion(int version) => _keks.ContainsKey(version);

    public byte[] Encrypt(ReadOnlySpan<byte> plaintext, int userId, string purpose, int? kekVersion = null)
    {
        var version = kekVersion ?? _currentVersion;
        if (!_keks.TryGetValue(version, out var kek))
        {
            throw new CryptographicException("The encryption key version is not configured.");
        }

        var envelope = new byte[HeaderSize + NonceSize + TagSize + plaintext.Length];
        envelope[0] = FormatVersion;
        envelope[1] = (byte)version;
        var nonce = envelope.AsSpan(HeaderSize, NonceSize);
        var tag = envelope.AsSpan(HeaderSize + NonceSize, TagSize);
        var ciphertext = envelope.AsSpan(HeaderSize + NonceSize + TagSize);
        RandomNumberGenerator.Fill(nonce);

        using var aes = new AesGcm(kek, TagSize);
        aes.Encrypt(nonce, plaintext, ciphertext, tag, AssociatedData(envelope[0], envelope[1], userId, purpose));
        return envelope;
    }

    public byte[] Decrypt(ReadOnlySpan<byte> envelope, int userId, string purpose)
    {
        if (envelope.Length < HeaderSize + NonceSize + TagSize || envelope[0] != FormatVersion)
        {
            throw new CryptographicException("The encrypted value is not in a supported format.");
        }

        if (!_keks.TryGetValue(envelope[1], out var kek))
        {
            throw new CryptographicException("The key version used to encrypt the value is not configured.");
        }

        var nonce = envelope.Slice(HeaderSize, NonceSize);
        var tag = envelope.Slice(HeaderSize + NonceSize, TagSize);
        var ciphertext = envelope[(HeaderSize + NonceSize + TagSize)..];
        var plaintext = new byte[ciphertext.Length];

        using var aes = new AesGcm(kek, TagSize);
        aes.Decrypt(nonce, ciphertext, tag, plaintext, AssociatedData(envelope[0], envelope[1], userId, purpose));
        return plaintext;
    }

    private static byte[] AssociatedData(byte format, byte kekVersion, int userId, string purpose)
    {
        var context = Encoding.UTF8.GetBytes(
            string.Create(System.Globalization.CultureInfo.InvariantCulture, $"DV1|user:{userId}|{purpose}"));
        var aad = new byte[HeaderSize + context.Length];
        aad[0] = format;
        aad[1] = kekVersion;
        context.CopyTo(aad, HeaderSize);
        return aad;
    }
}
