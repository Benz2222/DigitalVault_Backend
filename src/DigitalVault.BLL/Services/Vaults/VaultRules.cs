using DigitalVault.BLL.Common;
using DigitalVault.BLL.Exceptions;

namespace DigitalVault.BLL.Services.Vaults;

/// <summary>Input limits shared by the API validators and the services (a message is returned for a bad value, null when it is fine).</summary>
public static class VaultRules
{
    public const int NameMaxLength = 100;
    public const int DescriptionMaxLength = 500;

    public static string? NameError(string? name)
        => string.IsNullOrWhiteSpace(name) ? "Name is required."
            : name.Trim().Length > NameMaxLength ? $"Name must be at most {NameMaxLength} characters."
            : name.Contains('\0') ? "Name contains invalid characters." : null; // NUL is rejected by PostgreSQL text columns

    public static string? DescriptionError(string? description, int max = DescriptionMaxLength)
        => description is null ? null
            : description.Trim().Length > max ? $"Description must be at most {max} characters."
            : description.Contains('\0') ? "Description contains invalid characters." : null;
}

public static class AssetRules
{
    public const int NameMaxLength = 100;
    public const int CategoryMaxLength = 50;
    public const int DescriptionMaxLength = 1000;
    public const int MaxSecretFields = 20;
    public const int SecretKeyMaxLength = 50;
    public const int SecretValueMaxLength = 4000;
    public const int MaxBeneficiariesPerRequest = 20;

    public static IReadOnlyList<string> Categories { get; } =
        ["BankAccount", "Cryptocurrency", "EmailAccount", "SocialMedia", "CloudStorage", "Credential", "Document", "Other"];

    /// <summary>Case-insensitive match against the allowlist; returns the canonical spelling.</summary>
    public static string? NormalizeCategory(string? category)
        => Categories.FirstOrDefault(c => string.Equals(c, category?.Trim(), StringComparison.OrdinalIgnoreCase));

    public static string? NameError(string? name)
        => string.IsNullOrWhiteSpace(name) ? "Name is required."
            : name.Trim().Length > NameMaxLength ? $"Name must be at most {NameMaxLength} characters."
            : name.Contains('\0') ? "Name contains invalid characters." : null;

    public static string? CategoryError(string? category)
        => NormalizeCategory(category) is null ? $"Category must be one of: {string.Join(", ", Categories)}." : null;

    public static string? DescriptionError(string? description)
        => VaultRules.DescriptionError(description, DescriptionMaxLength);

    /// <summary>Messages never repeat a key or value (they may be sensitive).</summary>
    public static IReadOnlyList<string> SecretErrors(IReadOnlyDictionary<string, string>? secret)
    {
        var errors = new List<string>();
        if (secret is null)
        {
            return errors;
        }

        if (secret.Count > MaxSecretFields)
        {
            errors.Add($"The secret can have at most {MaxSecretFields} fields.");
        }

        if (secret.Keys.Any(k => string.IsNullOrWhiteSpace(k) || k.Length > SecretKeyMaxLength))
        {
            errors.Add($"Each secret field name must be 1-{SecretKeyMaxLength} characters.");
        }

        if (secret.Values.Any(v => v is null))
        {
            errors.Add("Secret field values must be strings.");
        }
        else if (secret.Values.Any(v => v.Length > SecretValueMaxLength))
        {
            errors.Add($"Each secret field value can have at most {SecretValueMaxLength} characters.");
        }

        return errors;
    }
}

public static class AllocationRules
{
    public static string? EmailError(string? email)
        => EmailNormalizer.IsPlausible(EmailNormalizer.Normalize(email)) ? null : "A valid email address is required.";

    public static string? PercentageError(decimal percentage)
        => percentage is <= 0 or > 100 ? "Percentage must be greater than 0 and at most 100."
            : decimal.Round(percentage, 2) != percentage ? "Percentage can have at most 2 decimal places." : null;
}

/// <summary>Collects field errors and throws one 400 <see cref="ValidationException"/>.</summary>
internal sealed class FieldErrors
{
    private readonly Dictionary<string, List<string>> _errors = new(StringComparer.Ordinal);

    public void Add(string field, string? message)
    {
        if (message is null)
        {
            return;
        }

        if (!_errors.TryGetValue(field, out var list))
        {
            _errors[field] = list = [];
        }

        list.Add(message);
    }

    public void AddRange(string field, IEnumerable<string> messages)
    {
        foreach (var message in messages)
        {
            Add(field, message);
        }
    }

    public void ThrowIfAny()
    {
        if (_errors.Count > 0)
        {
            throw new ValidationException("One or more validation errors occurred.",
                _errors.ToDictionary(e => e.Key, e => e.Value.ToArray()));
        }
    }
}
