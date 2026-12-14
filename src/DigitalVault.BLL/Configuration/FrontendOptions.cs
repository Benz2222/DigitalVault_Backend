using Microsoft.Extensions.Options;

namespace DigitalVault.BLL.Configuration;

public sealed class FrontendOptions
{
    public const string SectionName = "Frontend";

    /// <summary>Page of the web app that handles an invitation; the email link is this URL + "?token=...".</summary>
    public string InvitationUrl { get; set; } = "http://localhost:5173/invitations";
}

public sealed class FrontendOptionsValidator : IValidateOptions<FrontendOptions>
{
    public ValidateOptionsResult Validate(string? name, FrontendOptions options)
    {
        var url = options.InvitationUrl?.Trim();
        if (string.IsNullOrEmpty(url))
        {
            return ValidateOptionsResult.Success;
        }

        return Uri.TryCreate(url, UriKind.Absolute, out var uri)
               && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail("Frontend:InvitationUrl must be an absolute http or https URL.");
    }
}
