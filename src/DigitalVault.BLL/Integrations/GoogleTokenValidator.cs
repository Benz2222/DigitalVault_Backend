using System.Text.Json;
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
        if (!_options.IsConfigured || string.IsNullOrWhiteSpace(idToken) || !HasWellFormedStructure(idToken))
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

    /// <summary>
    /// Cheap structural check done before calling the library: Google.Apis.Auth only wraps some parse failures in
    /// InvalidJwtException and lets others escape (FormatException, ArgumentException, Newtonsoft JsonException), which would be
    /// a 500. Doing it here keeps "the client sent garbage" (401) apart from real faults such as a broken key response.
    /// Requires 3 non-empty base64url segments, header and payload decoding to JSON objects, and the fields the library reads
    /// having the expected JSON type. The signature is not checked here.
    /// </summary>
    private static bool HasWellFormedStructure(string token)
    {
        var parts = token.Split('.');
        if (parts.Length != 3 || parts.Any(p => p.Length == 0))
        {
            return false;
        }

        return TryParseObject(parts[0], out var header) && TryParseObject(parts[1], out var payload)
            && (header.TryGetProperty("alg", out var alg) is false || alg.ValueKind is JsonValueKind.String or JsonValueKind.Null)
            && (header.TryGetProperty("kid", out var kid) is false || kid.ValueKind is JsonValueKind.String or JsonValueKind.Null)
            && IsNumberOrAbsent(payload, "exp") && IsNumberOrAbsent(payload, "iat") && IsNumberOrAbsent(payload, "nbf")
            && IsStringOrAbsent(payload, "iss") && IsStringOrAbsent(payload, "sub") && IsStringOrAbsent(payload, "email")
            && IsStringOrAbsent(payload, "name");
    }

    private static bool IsNumberOrAbsent(JsonElement obj, string name)
        => !obj.TryGetProperty(name, out var v) || v.ValueKind is JsonValueKind.Number or JsonValueKind.Null;

    private static bool IsStringOrAbsent(JsonElement obj, string name)
        => !obj.TryGetProperty(name, out var v) || v.ValueKind is JsonValueKind.String or JsonValueKind.Null;

    private static bool TryParseObject(string base64Url, out JsonElement root)
    {
        root = default;
        foreach (var c in base64Url)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            {
                return false;
            }
        }

        if (base64Url.Length % 4 == 1)
        {
            return false;
        }

        try
        {
            var s = base64Url.Replace('-', '+').Replace('_', '/');
            s = s.PadRight(s.Length + (4 - s.Length % 4) % 4, '=');
            using var doc = JsonDocument.Parse(Convert.FromBase64String(s));
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            root = doc.RootElement.Clone();
            return true;
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            return false;
        }
    }
}
