using DigitalVault.BLL.DTOs.Common;

namespace DigitalVault.API.Models;

/// <summary>Multipart form of a document upload. The content type sent by the client is ignored (the server inspects the file).</summary>
public sealed class UploadDocumentForm
{
    /// <summary>PDF, PNG, JPEG or TXT, at most 10 MB.</summary>
    public IFormFile? File { get; set; }

    /// <summary>Will, OwnershipProof or Other.</summary>
    [ApiValues(ApiValueSets.DocumentTypes)]
    public string? DocumentType { get; set; }
}
