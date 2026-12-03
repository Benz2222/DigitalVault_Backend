using DigitalVault.API.Authorization;
using DigitalVault.API.Models;
using DigitalVault.BLL.DTOs.Common;
using DigitalVault.BLL.DTOs.Handover;
using DigitalVault.BLL.DTOs.Legal;
using DigitalVault.BLL.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace DigitalVault.API.Controllers;

[ApiController]
[Route("api/v1/legal")]
[Authorize(Policy = Policies.RequireLegalVerifier)]
public sealed class LegalController : ControllerBase
{
    private readonly ILegalReviewService _legalReview;

    public LegalController(ILegalReviewService legalReview)
    {
        _legalReview = legalReview;
    }

    [HttpGet("cases")]
    public async Task<ActionResult<PagedResult<LegalCaseSummaryDto>>> GetAssignedCases(
        [FromQuery] LegalCaseFilterQuery query, CancellationToken ct)
        => Ok(await _legalReview.GetAssignedCasesAsync(query.Status, query.Page, query.PageSize, ct));

    [HttpGet("cases/{caseId:int}")]
    public async Task<ActionResult<LegalCaseDetailDto>> GetCaseDetail(int caseId, CancellationToken ct)
        => Ok(await _legalReview.GetCaseDetailAsync(caseId, ct));

    [HttpGet("cases/{caseId:int}/documents")]
    public async Task<ActionResult<IReadOnlyList<HandoverDocumentDto>>> GetDocuments(int caseId, CancellationToken ct)
        => Ok(await _legalReview.GetDocumentsAsync(caseId, ct));

    [HttpGet("cases/{caseId:int}/documents/{documentId:int}/content")]
    public async Task<IActionResult> DownloadDocument(int caseId, int documentId, CancellationToken ct)
    {
        var download = await _legalReview.DownloadDocumentAsync(caseId, documentId, ct);
        return File(download.Content, download.ContentType, download.FileName);
    }

    [HttpPost("cases/{caseId:int}/documents/{documentId:int}/verify-signature")]
    public async Task<ActionResult<VerifySignatureResultDto>> VerifyDocumentSignature(
        int caseId, int documentId, CancellationToken ct)
        => Ok(await _legalReview.VerifyDocumentSignatureAsync(caseId, documentId, ct));

    [HttpPost("cases/{caseId:int}/approve")]
    public async Task<ActionResult<LegalDecisionResultDto>> Approve(
        int caseId,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ApproveCaseRequest? request,
        CancellationToken ct)
        => Ok(await _legalReview.ApproveAsync(caseId, request ?? new ApproveCaseRequest(null), ct));

    [HttpPost("cases/{caseId:int}/reject")]
    public async Task<ActionResult<LegalDecisionResultDto>> Reject(
        int caseId, RejectCaseRequest request, CancellationToken ct)
        => Ok(await _legalReview.RejectAsync(caseId, request, ct));

    [HttpPost("cases/{caseId:int}/request-info")]
    public async Task<ActionResult<LegalDecisionResultDto>> RequestAdditionalInfo(
        int caseId, RequestAdditionalInfoRequest request, CancellationToken ct)
        => Ok(await _legalReview.RequestAdditionalInfoAsync(caseId, request, ct));

    [HttpGet("history")]
    public async Task<ActionResult<PagedResult<LegalHistoryItemDto>>> GetHistory(
        [FromQuery] LegalHistoryFilterQuery query, CancellationToken ct)
        => Ok(await _legalReview.GetHistoryAsync(query.Decision, query.Page, query.PageSize, ct));
}
