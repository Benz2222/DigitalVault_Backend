using System.Text.Json;
using DigitalVault.API.Authorization;
using DigitalVault.API.Filters;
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

    [HttpPost("cases/{caseId:int}/complete")]
    [EnableRateLimiting("upload")]
    [RequestSizeLimit(MaxUploadRequestBytes)]
    public async Task<ActionResult<HandoverCaseSummaryDto>> CompleteCase(int caseId, CancellationToken ct)
    {
        if (Request.HasFormContentType)
        {
            IFormCollection formCollection;
            try
            {
                formCollection = await Request.ReadFormAsync(ct);
            }
            catch (InvalidDataException)
            {
                throw new ValidationException(
                    "One or more validation errors occurred.",
                    new Dictionary<string, string[]> { ["request"] = ["The value is invalid."] });
            }

            var note = formCollection.TryGetValue("note", out var values) ? values.FirstOrDefault() : null;
            var file = formCollection.Files.GetFile("file");
            var form = new CompleteHandoverForm(note, file);
            await RequestModelValidator.ValidateAsync(HttpContext, form, ct);

            if (form.File is not null)
            {
                await using var stream = form.File.OpenReadStream();
                var report = new UploadHandoverDocumentRequest(
                    stream,
                    form.File.FileName,
                    form.File.ContentType,
                    form.File.Length,
                    "CompletionReport");
                return Ok(await _handover.CompleteCaseAsync(caseId, new CompleteHandoverRequest(form.Note), report, ct));
            }

            return Ok(await _handover.CompleteCaseAsync(caseId, new CompleteHandoverRequest(form.Note), ct));
        }

        if (Request.HasJsonContentType())
        {
            CompleteHandoverRequest? body = null;
            if (Request.ContentLength is not 0)
            {
                try
                {
                    body = await Request.ReadFromJsonAsync<CompleteHandoverRequest>(ct);
                }
                catch (JsonException)
                {
                    throw new ValidationException(
                        "One or more validation errors occurred.",
                        new Dictionary<string, string[]> { ["request"] = ["The value is invalid."] });
                }
            }

            body ??= new CompleteHandoverRequest(null);
            await RequestModelValidator.ValidateAsync(HttpContext, body, ct);
            return Ok(await _handover.CompleteCaseAsync(caseId, body, ct));
        }

        if ((Request.ContentLength is null or 0) && string.IsNullOrWhiteSpace(Request.ContentType))
        {
            return Ok(await _handover.CompleteCaseAsync(caseId, new CompleteHandoverRequest(null), ct));
        }

        throw new UnsupportedMediaTypeException("Content-Type must be application/json or multipart/form-data.");
    }
}
