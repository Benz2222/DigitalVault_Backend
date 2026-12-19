using System.Text;
using Microsoft.Extensions.Options;

namespace DigitalVault.BLL.Configuration;

public sealed class JwtOptionsValidator : IValidateOptions<JwtOptions>
{
    public ValidateOptionsResult Validate(string? name, JwtOptions options)
    {
        var errors = new List<string>();
        if (Encoding.UTF8.GetByteCount(options.SigningKey ?? string.Empty) < JwtOptions.MinSigningKeyBytes)
        {
            errors.Add($"Jwt:SigningKey is missing or shorter than {JwtOptions.MinSigningKeyBytes} bytes. Set it with user-secrets or the Jwt__SigningKey environment variable.");
        }

        if (string.IsNullOrWhiteSpace(options.Issuer)) errors.Add("Jwt:Issuer is required.");
        if (string.IsNullOrWhiteSpace(options.Audience)) errors.Add("Jwt:Audience is required.");
        if (options.AccessTokenMinutes is < 1 or > 120) errors.Add("Jwt:AccessTokenMinutes must be between 1 and 120.");
        if (options.RefreshTokenDays is < 1 or > 90) errors.Add("Jwt:RefreshTokenDays must be between 1 and 90.");
        if (options.ClockSkewSeconds is < 0 or > 300) errors.Add("Jwt:ClockSkewSeconds must be between 0 and 300.");
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}

public sealed class OtpOptionsValidator : IValidateOptions<OtpOptions>
{
    public ValidateOptionsResult Validate(string? name, OtpOptions options)
    {
        var errors = new List<string>();
        if (Encoding.UTF8.GetByteCount(options.HashKey ?? string.Empty) < OtpOptions.MinHashKeyBytes)
        {
            errors.Add($"Otp:HashKey is missing or shorter than {OtpOptions.MinHashKeyBytes} bytes. Set it with user-secrets or the Otp__HashKey environment variable.");
        }

        if (options.ExpiryMinutes is < 1 or > 60) errors.Add("Otp:ExpiryMinutes must be between 1 and 60.");
        if (options.MaxAttempts is < 1 or > 10) errors.Add("Otp:MaxAttempts must be between 1 and 10.");
        if (options.ResendCooldownSeconds is < 0 or > 3600) errors.Add("Otp:ResendCooldownSeconds must be between 0 and 3600.");
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}

/// <summary>Rejects an unknown Email:Provider value.</summary>
public sealed class EmailOptionsValidator : IValidateOptions<EmailOptions>
{
    public ValidateOptionsResult Validate(string? name, EmailOptions options)
        => !EmailProviderSelector.IsKnownOrEmpty(options.Provider)
            ? ValidateOptionsResult.Fail("Email:Provider must be Gmail, Smtp or File (or empty).")
            : ValidateOptionsResult.Success;
}

/// <summary>When Email:Provider is Gmail, the Gmail settings must be complete. Never prints a value.</summary>
public sealed class GmailOptionsValidator : IValidateOptions<GmailOptions>
{
    private readonly IOptions<EmailOptions> _email;

    public GmailOptionsValidator(IOptions<EmailOptions> email)
    {
        _email = email;
    }

    public ValidateOptionsResult Validate(string? name, GmailOptions options)
    {
        if (!EmailProviderSelector.IsGmail(_email.Value.Provider))
        {
            return ValidateOptionsResult.Success;
        }

        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(options.ClientId)) errors.Add("Gmail:ClientId is required when Email:Provider is Gmail.");
        if (string.IsNullOrWhiteSpace(options.ClientSecret)) errors.Add("Gmail:ClientSecret is required when Email:Provider is Gmail.");
        if (string.IsNullOrWhiteSpace(options.RefreshToken)) errors.Add("Gmail:RefreshToken is required when Email:Provider is Gmail.");
        if (string.IsNullOrWhiteSpace(options.FromAddress)) errors.Add("Gmail:FromAddress is required when Email:Provider is Gmail.");
        if (options.TimeoutSeconds is < 1 or > 300) errors.Add("Gmail:TimeoutSeconds must be between 1 and 300.");
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}

/// <summary>SMTP settings are mandatory outside Development (where mails fall back to a local file), unless Gmail is the provider.</summary>
public sealed class SmtpOptionsValidator : IValidateOptions<SmtpOptions>
{
    private readonly bool _required;

    public SmtpOptionsValidator(bool required)
    {
        _required = required;
    }

    public ValidateOptionsResult Validate(string? name, SmtpOptions options)
    {
        if (!_required && !options.IsConfigured)
        {
            return ValidateOptionsResult.Success;
        }

        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(options.Host)) errors.Add("Smtp:Host is required outside Development.");
        if (string.IsNullOrWhiteSpace(options.FromAddress)) errors.Add("Smtp:FromAddress is required outside Development.");
        if (options.Port is < 1 or > 65535) errors.Add("Smtp:Port must be a valid port.");
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}

/// <summary>Every configured KEK must be 32 random bytes in Base64 and the current version must exist. Never prints a key.</summary>
public sealed class EncryptionOptionsValidator : IValidateOptions<EncryptionOptions>
{
    public ValidateOptionsResult Validate(string? name, EncryptionOptions options)
    {
        var errors = new List<string>();
        if (options.Keks is null || options.Keks.Count == 0)
        {
            errors.Add("Encryption:Keks is missing. Set Encryption:Keks:<version> (Base64, 32 bytes) with user-secrets or the Encryption__Keks__<version> environment variable.");
            return ValidateOptionsResult.Fail(errors);
        }

        foreach (var (version, value) in options.Keks)
        {
            if (!int.TryParse(version, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var v) || v is < 1 or > 255)
            {
                errors.Add($"Encryption:Keks:{version}: the version must be a number between 1 and 255.");
                continue;
            }

            if (!TryDecode(value, out var key) || key.Length != EncryptionOptions.KeyBytes)
            {
                errors.Add($"Encryption:Keks:{version} must be {EncryptionOptions.KeyBytes} random bytes encoded as Base64.");
            }
        }

        if (!options.Keks.ContainsKey(options.CurrentKekVersion.ToString(System.Globalization.CultureInfo.InvariantCulture)))
        {
            errors.Add("Encryption:CurrentKekVersion does not match any configured key in Encryption:Keks.");
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }

    /// <summary>True when the text is Base64 for exactly the KEK size.</summary>
    public static bool TryDecodeKey(string? value) => TryDecode(value, out var key) && key.Length == EncryptionOptions.KeyBytes;

    internal static bool TryDecode(string? value, out byte[] key)
    {
        key = [];
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        try
        {
            key = Convert.FromBase64String(value);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
