using DigitalVault.API.Authorization;
using DigitalVault.API.Filters;
using DigitalVault.API.Models;
using DigitalVault.BLL.DTOs.Assets;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Services.Vaults;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace DigitalVault.API.Controllers;

/// <summary>Documents of one asset of the Owner. Everything outside the Owner's vault/asset answers 404; storage keys are never returned.</summary>
[ApiController]
[Route("api/v1/vaults/{vaultId:int}/assets/{assetId:int}/documents")]
[Authorize(Policy = Policies.RequireOwner)]
public sealed class DocumentsController : ControllerBase
{
    // Slightly above the file limit so the multipart envelope fits; a bigger body is cut by the server and answers 413.
    private const long MaxRequestBytes = DocumentRules.MaxFileBytes + 256 * 1024;

    private readonly IDocumentService _documents;

    public DocumentsController(IDocumentService documents)
    {
        _documents = documents;
    }

    [HttpPost]
    [EnableRateLimiting("upload")]
    [MaxContentLength(MaxRequestBytes)]
    [RequestSizeLimit(MaxRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxRequestBytes)]
    [Consumes("multipart/form-data")]
    public async Task<ActionResult<DocumentDto>> Upload(int vaultId, int assetId, [FromForm] UploadDocumentForm form, CancellationToken ct)
    {
        await using var content = form.File!.OpenReadStream();
        var document = await _documents.UploadAsync(vaultId, assetId,
            new UploadDocumentRequest(form.File.FileName, form.DocumentType!, content), ct);
        return CreatedAtAction(nameof(Download), new { vaultId, assetId, documentId = document.Id }, document);
    }

    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<DocumentDto>>> List(int vaultId, int assetId, CancellationToken ct)
        => Ok(await _documents.ListAsync(vaultId, assetId, ct));

    /// <summary>Decrypted file as an attachment (audited). Never cached, never sniffed.</summary>
    [HttpGet("{documentId:int}/content")]
    public async Task<IActionResult> Download(int vaultId, int assetId, int documentId, CancellationToken ct)
    {
        var file = await _documents.DownloadAsync(vaultId, assetId, documentId, ct);
        Response.Headers.CacheControl = "no-store";
        Response.Headers.XContentTypeOptions = "nosniff";
        // fileDownloadName makes MVC send "attachment" with an RFC 5987 encoded filename*.
        return File(file.Content, file.ContentType, file.FileName);
    }

    [HttpDelete("{documentId:int}")]
    public async Task<IActionResult> Delete(int vaultId, int assetId, int documentId, CancellationToken ct)
    {
        await _documents.DeleteAsync(vaultId, assetId, documentId, ct);
        return NoContent();
    }
}
