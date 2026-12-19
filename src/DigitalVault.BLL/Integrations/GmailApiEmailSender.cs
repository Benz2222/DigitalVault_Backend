using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.Interfaces;
using Microsoft.Extensions.Options;
using MimeKit;

namespace DigitalVault.BLL.Integrations;

/// <summary>A Gmail API / OAuth call failed. The message carries only the step and HTTP status, never a token or a response body.</summary>
public sealed class GmailApiException : Exception
{
    public GmailApiException(string message, HttpStatusCode? statusCode = null, Exception? inner = null)
        : base(message, inner)
    {
        StatusCode = statusCode;
    }

    public HttpStatusCode? StatusCode { get; }
}

/// <summary>
/// Exchanges the long-lived refresh token for a short-lived access token and caches it until shortly before it expires.
/// Thread-safe. The token, client secret and refresh token are never logged or put in exception messages.
/// </summary>
public sealed class GmailAccessTokenProvider
{
    private static readonly TimeSpan RefreshMargin = TimeSpan.FromSeconds(60);

    private readonly HttpClient _http;
    private readonly GmailOptions _options;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _token;
    private DateTimeOffset _expiresAt;

    public GmailAccessTokenProvider(HttpClient http, IOptions<GmailOptions> options, TimeProvider time)
    {
        _http = http;
        _options = options.Value;
        _time = time;
    }

    public async Task<string> GetAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_token is not null && _time.GetUtcNow() < _expiresAt - RefreshMargin)
            {
                return _token;
            }

            return await RequestAsync(ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Drops the cached token if it is still the rejected one (another caller may already have refreshed it).</summary>
    public async Task InvalidateAsync(string rejectedToken, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_token == rejectedToken)
            {
                _token = null;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<string> RequestAsync(CancellationToken ct)
    {
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = _options.ClientId,
            ["client_secret"] = _options.ClientSecret,
            ["refresh_token"] = _options.RefreshToken,
        });

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, _options.TimeoutSeconds)));
        try
        {
            using var response = await _http.PostAsync(_options.TokenEndpoint, content, timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                throw new GmailApiException($"Gmail token exchange failed (HTTP {(int)response.StatusCode}).", response.StatusCode);
            }

            var body = await response.Content.ReadFromJsonAsync<TokenResponse>(timeout.Token);
            if (body is null || string.IsNullOrEmpty(body.AccessToken))
            {
                throw new GmailApiException("Gmail token exchange returned no access token.", response.StatusCode);
            }

            _token = body.AccessToken;
            _expiresAt = _time.GetUtcNow().AddSeconds(body.ExpiresIn > 0 ? body.ExpiresIn : 3600);
            return _token;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("Gmail token exchange timed out.");
        }
    }

    private sealed class TokenResponse
    {
        [JsonPropertyName("access_token")]
        public string? AccessToken { get; set; }

        [JsonPropertyName("expires_in")]
        public int ExpiresIn { get; set; }
    }
}

/// <summary>
/// Sends mail through the Gmail API (<c>users.messages.send</c>) over HTTPS. Error contract mirrors <see cref="SmtpEmailSender"/>:
/// a malformed address or a definitive 400/404 from Gmail throws <see cref="PermanentEmailFailureException"/> (no retry);
/// anything else (network, timeout, 5xx, 429, auth problems) is thrown as a transient failure so the dispatcher retries.
/// Nothing sensitive (tokens, message bodies) is logged or placed in exception messages.
/// </summary>
public sealed class GmailApiEmailSender : IEmailSender
{
    private readonly HttpClient _http;
    private readonly GmailOptions _options;
    private readonly GmailAccessTokenProvider _tokens;

    public GmailApiEmailSender(HttpClient http, IOptions<GmailOptions> options, GmailAccessTokenProvider tokens)
    {
        _http = http;
        _options = options.Value;
        _tokens = tokens;
    }

    public async Task SendAsync(EmailMessage message, CancellationToken ct = default)
    {
        var mime = new MimeMessage();
        mime.From.Add(new MailboxAddress(_options.FromName, _options.FromAddress));
        try
        {
            mime.To.Add(MailboxAddress.Parse(message.ToAddress));
        }
        catch (Exception ex) when (ex is ParseException or FormatException or ArgumentException)
        {
            throw new PermanentEmailFailureException(ex);
        }

        mime.Subject = message.Subject;
        mime.Body = new TextPart("plain") { Text = message.TextBody };

        string raw;
        using (var ms = new MemoryStream())
        {
            await mime.WriteToAsync(ms, ct);
            raw = Convert.ToBase64String(ms.ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        var status = await PostAsync(raw, forceFresh: false, ct);
        if (status == HttpStatusCode.Unauthorized)
        {
            status = await PostAsync(raw, forceFresh: true, ct);
        }

        if ((int)status is >= 200 and < 300)
        {
            return;
        }

        var failure = new GmailApiException($"Gmail send failed (HTTP {(int)status}).", status);
        if (status is HttpStatusCode.BadRequest or HttpStatusCode.NotFound)
        {
            throw new PermanentEmailFailureException(failure);
        }

        throw failure;
    }

    private async Task<HttpStatusCode> PostAsync(string raw, bool forceFresh, CancellationToken ct)
    {
        var token = await _tokens.GetAsync(ct);
        using var request = new HttpRequestMessage(HttpMethod.Post, _options.SendEndpoint)
        {
            Content = JsonContent.Create(new { raw }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, _options.TimeoutSeconds)));
        try
        {
            using var response = await _http.SendAsync(request, timeout.Token);
            if (response.StatusCode == HttpStatusCode.Unauthorized && !forceFresh)
            {
                await _tokens.InvalidateAsync(token, ct);
            }

            return response.StatusCode;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("Gmail send timed out.");
        }
    }
}

/// <summary>Gmail probe: performs only the OAuth token exchange, never sends mail.</summary>
public sealed class GmailEmailConnectivityChecker : IEmailConnectivityChecker
{
    private readonly GmailOptions _options;
    private readonly GmailAccessTokenProvider _tokens;

    public GmailEmailConnectivityChecker(IOptions<GmailOptions> options, GmailAccessTokenProvider tokens)
    {
        _options = options.Value;
        _tokens = tokens;
    }

    public string? Describe() => _options.IsConfigured ? $"Gmail API ({_options.FromAddress})" : null;

    public async Task<EmailConnectivityResult> CheckAsync(CancellationToken ct = default)
    {
        if (!_options.IsConfigured)
        {
            return new EmailConnectivityResult(false, "NotConfigured", "Gmail API is not configured.");
        }

        try
        {
            await _tokens.GetAsync(ct);
            return new EmailConnectivityResult(true, "Healthy", "Gmail API token exchange succeeded.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (GmailApiException ex)
        {
            var detail = ex.StatusCode is { } s ? "HTTP " + (int)s : ex.GetType().Name;
            return new EmailConnectivityResult(false, "Unhealthy", $"Gmail API check failed ({detail}).");
        }
        catch (Exception ex)
        {
            return new EmailConnectivityResult(false, "Unhealthy", $"Gmail API check failed ({ex.GetType().Name}).");
        }
    }
}

/// <summary>Not used for Smtp/File: reports "not configured" for the file fallback.</summary>
public sealed class NullEmailConnectivityChecker : IEmailConnectivityChecker
{
    public string? Describe() => null;

    public Task<EmailConnectivityResult> CheckAsync(CancellationToken ct = default)
        => Task.FromResult(new EmailConnectivityResult(false, "NotConfigured",
            "No mail provider is configured; mail is written to files (development fallback)."));
}
