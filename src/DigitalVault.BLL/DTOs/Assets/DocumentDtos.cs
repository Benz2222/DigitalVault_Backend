using DigitalVault.BLL.DTOs.Common;

namespace DigitalVault.BLL.DTOs.Assets;

/// <summary>Metadata of an uploaded document. The storage key/path is never exposed.</summary>
/// <param name="DocumentType">Will, OwnershipProof or Other.</param>
/// <param name="ContentType">Decided by the server from the file content (application/pdf, image/png, image/jpeg or text/plain).</param>
/// <param name="Sha256">Lowercase hex SHA-256 of the original (plaintext) file.</param>
public sealed record DocumentDto(
    int Id,
    int AssetId,
    string FileName,
    [property: ApiValues(ApiValueSets.DocumentTypes)]
    string DocumentType,
    string ContentType,
    long SizeBytes,
    string Sha256,
    DateTime UploadedAt);

/// <summary>Input of an upload. The service reads at most the size limit plus one byte from <paramref name="Content"/>.</summary>
public sealed record UploadDocumentRequest(string FileName, string DocumentType, Stream Content);

/// <summary>Decrypted file for download (returned only after the audit entry was committed).</summary>
public sealed record DocumentContentDto(string FileName, string ContentType, byte[] Content);

/// <summary><c>Instructions</c> is plain text up to 4000 characters; null or empty clears it. <c>Version</c> is read from the vault/asset.</summary>
public sealed record UpdateHandoverInstructionsRequest(string? Instructions, Guid Version);
