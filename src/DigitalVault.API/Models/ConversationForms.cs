namespace DigitalVault.API.Models;

public sealed record SendConversationMessageForm(string? Content, IFormFile? File);

public sealed record SendTextMessageBody(string? Content);
