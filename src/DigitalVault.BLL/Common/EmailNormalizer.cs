namespace DigitalVault.BLL.Common;

public static class EmailNormalizer
{
    public const int MaxLength = 150;

    /// <summary>Trim and lower-case; used before every store and lookup.</summary>
    public static string Normalize(string? email) => (email ?? string.Empty).Trim().ToLowerInvariant();

    /// <summary>Cheap structural check (the API validator does the format check; this guards service callers).</summary>
    public static bool IsPlausible(string normalizedEmail)
        => normalizedEmail.Length is > 0 and <= MaxLength
           && normalizedEmail.Contains('@')
           && !normalizedEmail.Any(c => char.IsWhiteSpace(c) || char.IsControl(c));
}
