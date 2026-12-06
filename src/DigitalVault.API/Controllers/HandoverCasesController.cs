using System.Text.Json;
using DigitalVault.API.Authorization;
using DigitalVault.API.Filters;
using DigitalVault.API.Models;
using DigitalVault.BLL.DTOs.Common;
using DigitalVault.BLL.DTOs.Conversation;
using DigitalVault.BLL.DTOs.Handover;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace DigitalVault.API.Controllers;

[ApiController]
[Route("api/v1/handover-cases")]
[Authorize]
public sealed class HandoverCasesController : ControllerBase
{
    private const long MaxUploadRequestBytes = 10L * 1024 * 1024 + 1024 * 1024;

    private readonly IHandoverService _handover;
    private readonly IHandoverConversationService _conversations;

    public HandoverCasesController(
        IHandoverService handover,
        IHandoverConversationService conversations)
    {
        _handover = handover;
        _conversations = conversations;
    }

    [HttpGet("{caseId:int}/timeline")]
    [Authorize(Policy = Policies.RequireHandoverTimeline)]
    public async Task<ActionResult<IReadOnlyList<CaseTimelineEntryDto>>> GetTimeline(int caseId, CancellationToken ct)
        => Ok(await _handover.GetTimelineAsync(caseId, ct));

    /// <summary>
    /// Lists conversation messages for a handover case (no rate limit).
    /// Allowed for the currently assigned Executor and Legal Verifier across both active and terminal case states.
    /// </summary>
    [HttpGet("{caseId:int}/conversation/messages")]
    [Authorize(Policy = Policies.RequireHandoverConversation)]
    public async Task<ActionResult<PagedResult<ConversationMessageDto>>> GetMessages(
        int caseId, [FromQuery] PagingQuery query, CancellationToken ct)
        => Ok(await _conversations.GetMessagesAsync(caseId, query.Page, query.PageSize, ct));

    /// <summary>
    /// Sends a message in the handover case conversation and broadcasts <c>MessageReceived</c> over SignalR.
    /// Supports either <c>application/json</c> (<c>{ "content": "..." }</c>) or <c>multipart/form-data</c> (<c>content</c> and/or <c>file</c>).
    /// Returns <c>409 CONVERSATION_READ_ONLY</c> once the case is in a terminal state (<c>Completed</c>, <c>Rejected</c>, <c>Declined</c>, <c>Cancelled</c>).
    /// </summary>
    [HttpPost("{caseId:int}/conversation/messages")]
    [Authorize(Policy = Policies.RequireHandoverConversation)]
    [EnableRateLimiting("upload")]
    [RequestSizeLimit(MaxUploadRequestBytes)]
    public async Task<ActionResult<ConversationMessageDto>> SendMessage(int caseId, CancellationToken ct)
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

            var content = formCollection.TryGetValue("content", out var values) ? values.FirstOrDefault() : null;
            var file = formCollection.Files.GetFile("file");
            var form = new SendConversationMessageForm(content, file);
            await RequestModelValidator.ValidateAsync(HttpContext, form, ct);

            if (form.File is not null)
            {
                await using var stream = form.File.OpenReadStream();
                var fileRequest = new SendConversationMessageRequest(
                    form.Content,
                    stream,
                    form.File.FileName,
                    form.File.ContentType,
                    form.File.Length);
                var fileDto = await _conversations.SendMessageAsync(caseId, fileRequest, ct);
                return CreatedAtAction(nameof(GetMessages), new { caseId }, fileDto);
            }

            var formTextRequest = new SendConversationMessageRequest(form.Content);
            var formTextDto = await _conversations.SendMessageAsync(caseId, formTextRequest, ct);
            return CreatedAtAction(nameof(GetMessages), new { caseId }, formTextDto);
        }

        if (Request.HasJsonContentType())
        {
            SendTextMessageBody? body;
            try
            {
                body = await Request.ReadFromJsonAsync<SendTextMessageBody>(ct);
            }
            catch (JsonException)
            {
                throw new ValidationException(
                    "One or more validation errors occurred.",
                    new Dictionary<string, string[]> { ["request"] = ["The value is invalid."] });
            }

            body ??= new SendTextMessageBody(null);
            await RequestModelValidator.ValidateAsync(HttpContext, body, ct);

            var jsonRequest = new SendConversationMessageRequest(body.Content);
            var jsonDto = await _conversations.SendMessageAsync(caseId, jsonRequest, ct);
            return CreatedAtAction(nameof(GetMessages), new { caseId }, jsonDto);
        }

        throw new UnsupportedMediaTypeException("Content-Type must be application/json or multipart/form-data.");
    }

    /// <summary>
    /// Marks unread messages from the counterpart as read and broadcasts <c>MessagesRead</c> over SignalR when <c>markedCount &gt; 0</c>.
    /// </summary>
    [HttpPost("{caseId:int}/conversation/read")]
    [Authorize(Policy = Policies.RequireHandoverConversation)]
    public async Task<ActionResult<MarkConversationReadResultDto>> MarkRead(int caseId, CancellationToken ct)
        => Ok(await _conversations.MarkReadAsync(caseId, ct));
}
