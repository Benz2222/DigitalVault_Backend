using DigitalVault.BLL.Interfaces;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Repositories.Interfaces;

namespace DigitalVault.BLL.Security;

/// <summary>An unwrapped data key. The caller zeroes <see cref="Key"/> when done.</summary>
public sealed record AssetDataKey(byte[] Key, int Version);

/// <summary>
/// The one place that finds or creates the data key (DEK) of an asset. Call <see cref="GetOrCreateAsync"/> at most once per
/// transaction for an asset. A concurrent first creation hits the unique index (AssetId, KeyVersion) and the second writer gets 409.
/// </summary>
public sealed class AssetKeyProvider
{
    private const string ActiveKeyStatus = "Active";

    private readonly IAssetRepository _assets;
    private readonly AssetSecretProtector _protector;
    private readonly IRuntimePolicyProvider? _policies;

    public AssetKeyProvider(
        IAssetRepository assets,
        AssetSecretProtector protector,
        IRuntimePolicyProvider? policies = null)
    {
        _assets = assets;
        _protector = protector;
        _policies = policies;
    }

    /// <summary>The asset's current data key, or null when the asset has none yet.</summary>
    public async Task<AssetDataKey?> FindAsync(int assetId, int ownerId, CancellationToken ct)
    {
        var key = await _assets.GetActiveKeyAsync(assetId, ct);
        return key is null ? null : new AssetDataKey(_protector.UnwrapDataKey(key.EncryptedKey, ownerId, assetId), key.KeyVersion);
    }

    public async Task<AssetDataKey> GetOrCreateAsync(int assetId, int ownerId, CancellationToken ct)
    {
        if (await FindAsync(assetId, ownerId, ct) is { } existing)
        {
            return existing;
        }

        int? kekVersion = _policies is not null
            ? (await _policies.GetEncryptionPolicyAsync(ct)).ActiveKekVersion
            : null;

        var dataKey = _protector.NewDataKey();
        _assets.AddKey(new EncryptionKey
        {
            AssetId = assetId,
            EncryptedKey = _protector.WrapDataKey(dataKey, ownerId, assetId, kekVersion),
            Algorithm = AssetSecretProtector.Algorithm,
            KeyVersion = 1,
            Status = ActiveKeyStatus,
        });
        return new AssetDataKey(dataKey, 1);
    }
}
