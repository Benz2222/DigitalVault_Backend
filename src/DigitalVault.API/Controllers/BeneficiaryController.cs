using DigitalVault.API.Authorization;
using DigitalVault.API.Models;
using DigitalVault.BLL.DTOs.Assets;
using DigitalVault.BLL.DTOs.Beneficiary;
using DigitalVault.BLL.DTOs.Common;
using DigitalVault.BLL.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.RateLimiting;

namespace DigitalVault.API.Controllers;

[ApiController]
[Route("api/v1/beneficiary")]
[Authorize(Policy = Policies.RequireBeneficiary)]
public sealed class BeneficiaryController : ControllerBase
{
    private readonly IBeneficiaryReceiptService _receipts;

    public BeneficiaryController(IBeneficiaryReceiptService receipts)
    {
        _receipts = receipts;
    }

    [HttpPost("inheritances/{grantId:int}/receipt")]
    public async Task<ActionResult<BeneficiaryReceiptDto>> ConfirmReceipt(
        int grantId,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ConfirmReceiptRequest? request,
        CancellationToken ct)
        => Ok(await _receipts.ConfirmReceiptAsync(grantId, request ?? new ConfirmReceiptRequest(null), ct));

    /// <summary>Vaults the caller was designated in (no assets, no step-up needed).</summary>
    [HttpGet("designations")]
    public async Task<ActionResult<IReadOnlyList<DesignationDto>>> Designations(
        [FromServices] IBeneficiaryAccessService access, CancellationToken ct)
        => Ok(await access.GetDesignationsAsync(ct));

    /// <summary>Sends a verification code to the caller's email.</summary>
    [HttpPost("step-up/request")]
    [EnableRateLimiting("otp")]
    public async Task<ActionResult<StepUpChallengeDto>> RequestStepUp(
        [FromServices] IBeneficiaryStepUpService stepUp, CancellationToken ct)
        => Ok(await stepUp.RequestAsync(ct));

    [HttpPost("step-up/verify")]
    [EnableRateLimiting("sensitive")]
    public async Task<ActionResult<StepUpVerifyResponse>> VerifyStepUp(
        StepUpVerifyRequest request, [FromServices] IBeneficiaryStepUpService stepUp, CancellationToken ct)
        => Ok(await stepUp.VerifyAsync(request, ct));

    /// <summary>The caller's grants. Needs a valid step-up.</summary>
    [HttpGet("inheritances")]
    public async Task<ActionResult<PagedResult<InheritanceSummaryDto>>> Inheritances(
        [FromQuery] PagingQuery query, [FromServices] IBeneficiaryAccessService access, CancellationToken ct)
        => Ok(await access.ListInheritancesAsync(query.Page, query.PageSize, ct));

    /// <summary>The granted asset with its decrypted secret (audited). Needs a valid step-up; never cached.</summary>
    [HttpGet("inheritances/{grantId:int}")]
    [EnableRateLimiting("inheritance")]
    public async Task<ActionResult<InheritanceDetailDto>> Inheritance(
        int grantId, [FromServices] IBeneficiaryAccessService access, CancellationToken ct)
    {
        var detail = await access.GetInheritanceAsync(grantId, ct);
        Response.Headers.CacheControl = "no-store";
        return Ok(detail);
    }

    [HttpGet("inheritances/{grantId:int}/documents")]
    public async Task<ActionResult<IReadOnlyList<DocumentDto>>> InheritanceDocuments(
        int grantId, [FromServices] IBeneficiaryAccessService access, CancellationToken ct)
        => Ok(await access.ListDocumentsAsync(grantId, ct));

    /// <summary>Decrypted file as an attachment (audited). Never cached, never sniffed.</summary>
    [HttpGet("inheritances/{grantId:int}/documents/{documentId:int}/content")]
    [EnableRateLimiting("inheritance")]
    public async Task<IActionResult> DownloadInheritanceDocument(
        int grantId, int documentId, [FromServices] IBeneficiaryAccessService access, CancellationToken ct)
    {
        var file = await access.DownloadDocumentAsync(grantId, documentId, ct);
        Response.Headers.CacheControl = "no-store";
        Response.Headers.XContentTypeOptions = "nosniff";
        return File(file.Content, file.ContentType, file.FileName);
    }
}
