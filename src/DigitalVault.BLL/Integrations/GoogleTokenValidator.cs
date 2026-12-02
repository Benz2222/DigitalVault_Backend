using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Interfaces;
using Google.Apis.Auth;
using Microsoft.Extensions.Options;

namespace DigitalVault.BLL.Integrations;

/// <summary>
/// Validates a Google ID token with Google.Apis.Auth: signature (Google's published keys), audience = the configured client
/// id, issuer, expiry. The token is never logged and never stored.
/// </summary>
public sealed class GoogleTokenValidator : IGoogleTokenValidator
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly GoogleOptions _options;
    private readonly Func<string, GoogleJsonWebSignature.ValidationSettings, Task<GoogleJsonWebSignature.Payload>> _validate;

    public GoogleTokenValidator(IOptions<GoogleOptions> options)
        : this(options, (token, settings) => GoogleJsonWebSignature.ValidateAsync(token, settings))
    {
    }

    /// <summary>Lets a test replace the call to Google (the library call is static).</summary>
    public GoogleTokenValidator(
        IOptions<GoogleOptions> options,
        Func<string, GoogleJsonWebSignature.ValidationSettings, Task<GoogleJsonWebSignature.Payload>> validate)
    {
        _options = options.Value;
        _validate = validate;
    }

    public async Task<GoogleIdentity?> ValidateAsync(string idToken, CancellationToken ct = default)
    {
        if (!_options.IsConfigured || string.IsNullOrWhiteSpace(idToken))
        {
            return null;
        }

        try
        {
            var payload = await _validate(idToken, new GoogleJsonWebSignature.ValidationSettings { Audience = [_options.ClientId] })
                .WaitAsync(Timeout, ct);
            if (string.IsNullOrWhiteSpace(payload.Subject) || string.IsNullOrWhiteSpace(payload.Email))
            {
                return null;
            }

            return new GoogleIdentity(payload.Subject, payload.Email, payload.EmailVerified, payload.Name);
        }
        catch (InvalidJwtException)
        {
            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutException
            || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            // Google's key endpoint could not be reached or timed out (a client-side timeout surfaces as a cancellation):
            // not the caller's fault, so not a 401. A cancellation by the caller itself is not caught here.
            throw new ServiceUnavailableException("Google sign-in is temporarily unavailable.", "GOOGLE_UNAVAILABLE", ex);
        }
    }
}
