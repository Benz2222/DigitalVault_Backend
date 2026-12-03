using DigitalVault.BLL.DTOs.Common;

namespace DigitalVault.BLL.DTOs.Vaults;

/// <summary>Name and description are plain text: never put secrets in them (secrets belong in an asset's <c>secret</c>).</summary>
public sealed record CreateVaultRequest(string Name, string? Description);

/// <summary><c>Version</c> is the value read from the vault; a stale version is rejected with 409.</summary>
public sealed record UpdateVaultRequest(string Name, string? Description, Guid Version);

/// <param name="Status">Draft (legacy rows), Active, UnderHandover, Released or Closed.</param>
public sealed record VaultDto(
    int Id,
    string Name,
    string? Description,
    [property: ApiValues(ApiValueSets.VaultStatuses)]
    string Status,
    int AssetCount,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    Guid Version);

/// <summary>Vault detail: like <see cref="VaultDto"/> plus the decrypted handover instructions (null when none).</summary>
public sealed record VaultDetailDto(
    int Id,
    string Name,
    string? Description,
    [property: ApiValues(ApiValueSets.VaultStatuses)]
    string Status,
    int AssetCount,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    Guid Version,
    string? HandoverInstructions);
