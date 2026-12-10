using DigitalVault.API.Authorization;
using DigitalVault.API.Models;
using DigitalVault.BLL.DTOs.Common;
using DigitalVault.BLL.DTOs.Executor;
using DigitalVault.BLL.DTOs.Handover;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.RateLimiting;

namespace DigitalVault.API.Controllers;

[ApiController]
[Route("api/v1/executor")]
[Authorize(Policy = Policies.RequireExecutor)]
public sealed class ExecutorController : ControllerBase
{
    private const long MaxUploadRequestBytes = 10L * 1024 * 1024 + 1024 * 1024;

    private readonly IExecutorService _executors;
    private readonly IHandoverService _handover;

    public ExecutorController(IExecutorService executors, IHandoverService handover)
    {
        _executors = executors;
        _handover = handover;
    }

    [HttpGet("assignments")]
    public async Task<ActionResult<PagedResult<ExecutorAssignmentDto>>> GetAssignments(
        [FromQuery] ExecutorAssignmentFilterQuery query, CancellationToken ct)
        => Ok(await _executors.GetMyAssignmentsAsync(query.Status, query.Page, query.PageSize, ct));

    [HttpPost("assignments/{assignmentId:int}/accept")]
    public async Task<ActionResult<ExecutorAssignmentDto>> AcceptAssignment(int assignmentId, CancellationToken ct)
        => Ok(await _executors.AcceptAssignmentAsync(assignmentId, ct));

    [HttpPost("assignments/{assignmentId:int}/decline")]
    public async Task<ActionResult<ExecutorAssignmentDto>> DeclineAssignment(
        int assignmentId, DeclineAssignmentRequest request, CancellationToken ct)
        => Ok(await _executors.DeclineAssignmentAsync(assignmentId, request, ct));

    [HttpPost("assignments/{assignmentId:int}/handover-cases")]
    public async Task<ActionResult<HandoverCaseSummaryDto>> OpenHandoverCase(int assignmentId, CancellationToken ct)
    {
        var dto = await _handover.OpenByExecutorAsync(assignmentId, ct);
        return CreatedAtAction(nameof(GetCaseDetail), new { caseId = dto.CaseId }, dto);
    }

    [HttpGet("cases")]
    public async Task<ActionResult<PagedResult<HandoverCaseSummaryDto>>> GetCases(
        [FromQuery] HandoverCaseFilterQuery query, CancellationToken ct)
        => Ok(await _handover.GetExecutorCasesAsync(query.Status, query.Page, query.PageSize, ct));

    [HttpGet("cases/{caseId:int}")]
    public async Task<ActionResult<HandoverCaseDetailDto>> GetCaseDetail(int caseId, CancellationToken ct)
        => Ok(await _handover.GetExecutorCaseDetailAsync(caseId, ct));

    [HttpPost("cases/{caseId:int}/accept")]
    public async Task<ActionResult<HandoverCaseSummaryDto>> AcceptCase(int caseId, CancellationToken ct)
        => Ok(await _handover.AcceptCaseAsync(caseId, ct));

    [HttpPost("cases/{caseId:int}/decline")]
    public async Task<ActionResult<HandoverCaseSummaryDto>> DeclineCase(
        int caseId, DeclineCaseRequest request, CancellationToken ct)
        => Ok(await _handover.DeclineCaseAsync(caseId, request, ct));

    [HttpPost("cases/{caseId:int}/death-certificate")]
    [EnableRateLimiting("upload")]
    [RequestSizeLimit(MaxUploadRequestBytes)]
    [Consumes("multipart/form-data")]
    public async Task<ActionResult<HandoverDocumentDto>> UploadDeathCertificate(
        int caseId, [FromForm] UploadDeathCertificateForm form, CancellationToken ct)
    {
        var file = form.File ?? throw new ValidationException(
            "One or more validation errors occurred.",
            new Dictionary<string, string[]> { ["file"] = ["'File' must not be empty."] });

        await using var stream = file.OpenReadStream();
        var request = new UploadHandoverDocumentRequest(
            stream,
            file.FileName,
            file.ContentType,
            file.Length,
            "DeathCertificate");

        var dto = await _handover.UploadDeathCertificateAsync(caseId, request, ct);
        return CreatedAtAction(nameof(GetDocuments), new { caseId }, dto);
    }

    [HttpPost("cases/{caseId:int}/documents")]
    [EnableRateLimiting("upload")]
    [RequestSizeLimit(MaxUploadRequestBytes)]
    [Consumes("multipart/form-data")]
    public async Task<ActionResult<HandoverDocumentDto>> UploadDocument(
        int caseId, [FromForm] UploadHandoverDocumentForm form, CancellationToken ct)
    {
        var file = form.File ?? throw new ValidationException(
            "One or more validation errors occurred.",
            new Dictionary<string, string[]> { ["file"] = ["'File' must not be empty."] });

        await using var stream = file.OpenReadStream();
        var request = new UploadHandoverDocumentRequest(
            stream,
            file.FileName,
            file.ContentType,
            file.Length,
            form.DocumentType);

        var dto = await _handover.UploadDocumentAsync(caseId, request, ct);
        return CreatedAtAction(nameof(GetDocuments), new { caseId }, dto);
    }

    [HttpGet("cases/{caseId:int}/documents")]
    public async Task<ActionResult<IReadOnlyList<HandoverDocumentDto>>> GetDocuments(int caseId, CancellationToken ct)
        => Ok(await _handover.GetExecutorDocumentsAsync(caseId, ct));

    [HttpGet("cases/{caseId:int}/documents/{documentId:int}/content")]
    public async Task<IActionResult> DownloadDocument(int caseId, int documentId, CancellationToken ct)
    {
        var download = await _handover.DownloadExecutorDocumentAsync(caseId, documentId, ct);
        return File(download.Content, download.ContentType, download.FileName);
    }

    [HttpPost("cases/{caseId:int}/submit")]
    public async Task<ActionResult<HandoverCaseSummaryDto>> SubmitCase(
        int caseId,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] SubmitHandoverRequest? request,
        CancellationToken ct)
        => Ok(await _handover.SubmitForLegalReviewAsync(caseId, request ?? new SubmitHandoverRequest(null), ct));

    /// <summary>
    /// Releases beneficiary access grants for a legally approved handover case
    /// (<c>Approved</c> -&gt; <c>In_Progress</c>, Vault -&gt; <c>Released</c>).
    /// Enforces cooling-off delay if <c>Handover:CoolingOffHours</c> is greater than zero.
    /// </summary>
    [HttpPost("cases/{caseId:int}/release")]
    public async Task<ActionResult<HandoverCaseSummaryDto>> ReleaseCase(
        int caseId,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ReleaseHandoverRequest? request,
        CancellationToken ct)
        => Ok(await _handover.ReleaseCaseAsync(caseId, request ?? new ReleaseHandoverRequest(null), ct));

    /// <summary>
    /// Completes a released handover case (<c>In_Progress</c> -&gt; <c>Completed</c>, Vault -&gt; <c>Closed</c>).
    /// Done manually by the assigned executor; beneficiaries keep access to their grants afterwards.
    /// </summary>
    [HttpPost("cases/{caseId:int}/complete")]
    public async Task<ActionResult<HandoverCaseSummaryDto>> CompleteCase(
        int caseId,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] CompleteHandoverRequest? request,
        CancellationToken ct)
        => Ok(await _handover.CompleteCaseAsync(caseId, request ?? new CompleteHandoverRequest(null), ct));
}
