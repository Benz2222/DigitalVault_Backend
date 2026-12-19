namespace DigitalVault.BLL.Configuration;

public sealed class JwtOptions
{
    public const string SectionName = "Jwt";

    public const int MinSigningKeyBytes = 32;

    /// <summary>HMAC signing key (secret). At least <see cref="MinSigningKeyBytes"/> bytes (UTF-8).</summary>
    public string SigningKey { get; set; } = string.Empty;

    public string Issuer { get; set; } = string.Empty;

    public string Audience { get; set; } = string.Empty;

    public int AccessTokenMinutes { get; set; } = 15;

    public int RefreshTokenDays { get; set; } = 7;

    public int ClockSkewSeconds { get; set; } = 30;
}

public sealed class OtpOptions
{
    public const string SectionName = "Otp";

    public const int MinHashKeyBytes = 32;

    /// <summary>Server key for the HMAC of one-time codes (secret). At least <see cref="MinHashKeyBytes"/> bytes (UTF-8).</summary>
    public string HashKey { get; set; } = string.Empty;

    public int ExpiryMinutes { get; set; } = 5;

    public int MaxAttempts { get; set; } = 5;

    public int ResendCooldownSeconds { get; set; } = 60;

    /// <summary>How long a verified beneficiary step-up stays valid.</summary>
    public int StepUpValidMinutes { get; set; } = 15;
}

public sealed class SmtpOptions
{
    public const string SectionName = "Smtp";

    public string Host { get; set; } = string.Empty;

    public int Port { get; set; } = 587;

    public string UserName { get; set; } = string.Empty;

    public string Password { get; set; } = string.Empty;

    public string FromAddress { get; set; } = string.Empty;

    public string FromName { get; set; } = "DigitalVault";

    /// <summary>Network timeout for each SMTP operation (connect, send).</summary>
    public int TimeoutSeconds { get; set; } = 15;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Host) && !string.IsNullOrWhiteSpace(FromAddress);
}

public sealed class EmailOptions
{
    public const string SectionName = "Email";

    /// <summary>Development-only: directory where mails are written when SMTP is not configured.</summary>
    public string DropDirectory { get; set; } = string.Empty;

    /// <summary>"Gmail", "Smtp" or "File" (case-insensitive). Empty = Smtp when SMTP is configured, otherwise File.</summary>
    public string Provider { get; set; } = string.Empty;
}

public enum EmailProviderKind
{
    Smtp,
    Gmail,
    File,
}

public static class EmailProviderSelector
{
    public static bool IsGmail(string? provider) => string.Equals(provider?.Trim(), "Gmail", StringComparison.OrdinalIgnoreCase);

    public static bool IsKnownOrEmpty(string? provider)
    {
        var p = provider?.Trim() ?? string.Empty;
        return p.Length == 0 || IsGmail(p)
            || p.Equals("Smtp", StringComparison.OrdinalIgnoreCase) || p.Equals("File", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Null when <see cref="EmailOptions.Provider"/> holds an unknown value.</summary>
    public static EmailProviderKind? Resolve(EmailOptions email, SmtpOptions smtp)
    {
        var p = (email.Provider ?? string.Empty).Trim();
        if (p.Length == 0)
        {
            return smtp.IsConfigured ? EmailProviderKind.Smtp : EmailProviderKind.File;
        }

        if (p.Equals("Gmail", StringComparison.OrdinalIgnoreCase)) return EmailProviderKind.Gmail;
        if (p.Equals("Smtp", StringComparison.OrdinalIgnoreCase)) return EmailProviderKind.Smtp;
        if (p.Equals("File", StringComparison.OrdinalIgnoreCase)) return EmailProviderKind.File;
        return null;
    }
}

/// <summary>Gmail API sender (HTTPS, port 443). ClientSecret and RefreshToken are secrets.</summary>
public sealed class GmailOptions
{
    public const string SectionName = "Gmail";

    public string ClientId { get; set; } = string.Empty;

    public string ClientSecret { get; set; } = string.Empty;

    public string RefreshToken { get; set; } = string.Empty;

    public string FromAddress { get; set; } = string.Empty;

    public string FromName { get; set; } = "DigitalVault";

    public int TimeoutSeconds { get; set; } = 30;

    /// <summary>Overridable only so tests can point at a fake.</summary>
    public string TokenEndpoint { get; set; } = "https://oauth2.googleapis.com/token";

    /// <summary>Overridable only so tests can point at a fake.</summary>
    public string SendEndpoint { get; set; } = "https://gmail.googleapis.com/gmail/v1/users/me/messages/send";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret)
        && !string.IsNullOrWhiteSpace(RefreshToken) && !string.IsNullOrWhiteSpace(FromAddress);
}

/// <summary>
/// Key-encryption keys for application-level encryption (TOTP secrets now, asset payloads later). Each KEK is 32 random
/// bytes, Base64 encoded, configured as <c>Encryption:Keks:{version}</c>; new data is encrypted under
/// <see cref="CurrentKekVersion"/>, old versions stay configured so existing data can still be read.
/// </summary>
public sealed class EncryptionOptions
{
    public const string SectionName = "Encryption";

    public const int KeyBytes = 32;

    /// <summary>Version (1-255) to Base64 key (secret).</summary>
    public Dictionary<string, string> Keks { get; set; } = new();

    public int CurrentKekVersion { get; set; } = 1;

    /// <summary>Development only: file that keeps the generated key between restarts. Empty = <c>App_Data/dev-kek.txt</c> under the content root.</summary>
    public string DevKeyFile { get; set; } = string.Empty;
}

public sealed class GoogleOptions
{
    public const string SectionName = "Google";

    /// <summary>OAuth client id the ID token audience must equal. Empty = Google sign-in is switched off (503).</summary>
    public string ClientId { get; set; } = string.Empty;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ClientId);
}
