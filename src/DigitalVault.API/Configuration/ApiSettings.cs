using System.Security.Cryptography;
using DigitalVault.BLL.Configuration;
using Microsoft.Extensions.Options;

namespace DigitalVault.API.Configuration;

public sealed class CorsSettings
{
    public const string SectionName = "Cors";

    /// <summary>Exact origins allowed to call the API from a browser (default: none).</summary>
    public string[] AllowedOrigins { get; set; } = [];
}

public sealed class CorsSettingsValidator : IValidateOptions<CorsSettings>
{
    public ValidateOptionsResult Validate(string? name, CorsSettings options)
    {
        var errors = options.AllowedOrigins
            .Where(o => !Uri.TryCreate(o, UriKind.Absolute, out var uri)
                        || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                        || o.EndsWith('/'))
            .Select(_ => "Cors:AllowedOrigins entries must be exact http(s) origins such as https://app.example.com (no wildcard, no trailing slash).")
            .Distinct()
            .ToList();
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}

public sealed class ReverseProxySettings
{
    public const string SectionName = "ReverseProxy";

    /// <summary>
    /// Name of the request header in which the platform's edge proxy puts the real client IP (for example
    /// CF-Connecting-IP behind Cloudflare). Empty (default) = no proxy: the direct connection address is used.
    /// </summary>
    public string ClientIpHeader { get; set; } = string.Empty;
}

public sealed partial class ReverseProxySettingsValidator : IValidateOptions<ReverseProxySettings>
{
    public ValidateOptionsResult Validate(string? name, ReverseProxySettings options)
    {
        var header = options.ClientIpHeader;
        if (string.IsNullOrEmpty(header))
        {
            return ValidateOptionsResult.Success;
        }

        if (!HeaderToken().IsMatch(header))
        {
            return ValidateOptionsResult.Fail("ReverseProxy:ClientIpHeader must be a valid HTTP header name.");
        }

        if (string.Equals(header, "X-Forwarded-For", StringComparison.OrdinalIgnoreCase))
        {
            return ValidateOptionsResult.Fail(
                "ReverseProxy:ClientIpHeader must not be X-Forwarded-For: proxies append to it, so a client can spoof it. " +
                "Use a header the edge proxy overwrites, such as CF-Connecting-IP.");
        }

        return ValidateOptionsResult.Success;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^[!#$%&'*+\-.^_`|~0-9A-Za-z]+$")]
    private static partial System.Text.RegularExpressions.Regex HeaderToken();
}

public sealed class RateLimitPolicySettings
{
    public int PermitLimit { get; set; }

    public int WindowSeconds { get; set; } = 60;
}

public sealed class RateLimitSettings
{
    public const string SectionName = "RateLimiting";

    public RateLimitPolicySettings Auth { get; set; } = new() { PermitLimit = 10, WindowSeconds = 60 };

    public RateLimitPolicySettings Otp { get; set; } = new() { PermitLimit = 5, WindowSeconds = 60 };

    /// <summary>Sensitive account changes (password, 2FA, sessions), counted per signed-in user.</summary>
    public RateLimitPolicySettings Sensitive { get; set; } = new() { PermitLimit = 10, WindowSeconds = 60 };

    /// <summary>Document/evidence uploads, counted per signed-in user (20 requests/hour).</summary>
    public RateLimitPolicySettings Upload { get; set; } = new() { PermitLimit = 20, WindowSeconds = 3600 };
}

public sealed class RateLimitSettingsValidator : IValidateOptions<RateLimitSettings>
{
    public ValidateOptionsResult Validate(string? name, RateLimitSettings options)
    {
        var errors = new List<string>();
        Check("Auth", options.Auth);
        Check("Otp", options.Otp);
        Check("Sensitive", options.Sensitive);
        Check("Upload", options.Upload);
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);

        void Check(string policy, RateLimitPolicySettings s)
        {
            if (s.PermitLimit < 1) errors.Add($"RateLimiting:{policy}:PermitLimit must be at least 1.");
            if (s.WindowSeconds < 1) errors.Add($"RateLimiting:{policy}:WindowSeconds must be at least 1.");
        }
    }
}

/// <summary>
/// Development conveniences, applied before validation: random per-process keys when none are configured (tokens and
/// pending OTPs then do not survive a restart) and the default mail drop directory. Outside Development nothing is
/// invented, so a missing key fails fast at startup.
/// </summary>
internal sealed class DevelopmentDefaults :
    IPostConfigureOptions<JwtOptions>,
    IPostConfigureOptions<OtpOptions>,
    IPostConfigureOptions<EmailOptions>,
    IPostConfigureOptions<EncryptionOptions>,
    IPostConfigureOptions<StorageOptions>
{
    private readonly IHostEnvironment _environment;
    private readonly ILogger<DevelopmentDefaults> _logger;

    public DevelopmentDefaults(IHostEnvironment environment, ILogger<DevelopmentDefaults> logger)
    {
        _environment = environment;
        _logger = logger;
    }

    public void PostConfigure(string? name, JwtOptions options)
    {
        if (_environment.IsDevelopment() && string.IsNullOrWhiteSpace(options.SigningKey))
        {
            options.SigningKey = RandomKey();
            _logger.LogWarning("Jwt:SigningKey is not configured; using a random per-process key (Development only).");
        }
    }

    public void PostConfigure(string? name, OtpOptions options)
    {
        if (_environment.IsDevelopment() && string.IsNullOrWhiteSpace(options.HashKey))
        {
            options.HashKey = RandomKey();
            _logger.LogWarning("Otp:HashKey is not configured; using a random per-process key (Development only).");
        }
    }

    public void PostConfigure(string? name, EmailOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.DropDirectory))
        {
            options.DropDirectory = Path.Combine(_environment.ContentRootPath, "App_Data", "mail");
        }
    }

    /// <summary>
    /// Development only, when no KEK is configured: a random key is generated once and kept in a git-ignored file under
    /// App_Data, because a per-process key would make stored TOTP secrets unreadable after every restart. If the file cannot
    /// be read or written, an in-memory key is used instead (secrets then do not survive a restart) and a warning is logged.
    /// Outside Development nothing is invented, so a missing key stops the host at startup. The key is never logged.
    /// </summary>
    public void PostConfigure(string? name, EncryptionOptions options)
    {
        if (!_environment.IsDevelopment() || options.Keks.Count > 0)
        {
            return;
        }

        var path = string.IsNullOrWhiteSpace(options.DevKeyFile)
            ? Path.Combine(_environment.ContentRootPath, "App_Data", "dev-kek.txt")
            : options.DevKeyFile;
        string? key = null;
        try
        {
            if (File.Exists(path))
            {
                var stored = File.ReadAllText(path).Trim();
                if (EncryptionOptionsValidator.TryDecodeKey(stored))
                {
                    key = stored;
                }
                else
                {
                    _logger.LogWarning("The development encryption key file is not a valid key; using an in-memory key instead (Development only).");
                }
            }
            else
            {
                var generated = Convert.ToBase64String(RandomNumberGenerator.GetBytes(EncryptionOptions.KeyBytes));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, generated);
                key = generated;
                _logger.LogWarning("Encryption:Keks is not configured; generated a development key file under App_Data (git-ignored, Development only).");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("The development encryption key file cannot be used ({ExceptionType}); using an in-memory key (Development only, TOTP secrets will not survive a restart).",
                ex.GetType().Name);
        }

        options.Keks["1"] = key ?? Convert.ToBase64String(RandomNumberGenerator.GetBytes(EncryptionOptions.KeyBytes));
        options.CurrentKekVersion = 1;
    }

    public void PostConfigure(string? name, StorageOptions options)
    {
        if (_environment.IsDevelopment() && string.IsNullOrWhiteSpace(options.RootPath))
        {
            options.RootPath = Path.Combine(_environment.ContentRootPath, "App_Data", "storage");
        }
    }

    private static string RandomKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));
}
