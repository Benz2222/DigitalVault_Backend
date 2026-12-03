namespace DigitalVault.BLL.Security;

/// <summary>
/// Password rules for NEW passwords (register; later reset/change). Login must not apply <see cref="MinLength"/>
/// to the submitted password, only <see cref="MaxLength"/>.
/// </summary>
public static class PasswordPolicy
{
    /// <summary>Minimum length of a new password. Change it here only.</summary>
    public const int MinLength = 12;

    public const int MaxLength = 128;

    public static string LengthMessage => $"Password must be {MinLength}-{MaxLength} characters long.";

    /// <summary>OpenAPI description of a NEW password field.</summary>
    public const string NewPasswordDescription =
        "New password (length limits: see minLength/maxLength). Must contain at least 1 letter and 1 digit; a special character is not required.";

    public const string CompositionMessage = "Password must contain at least one letter and one digit.";

    /// <summary>Returns the violated rules (empty when the password is acceptable).</summary>
    public static IReadOnlyList<string> Validate(string? password)
    {
        var errors = new List<string>();
        if (string.IsNullOrEmpty(password))
        {
            errors.Add(LengthMessage);
            return errors;
        }

        if (password.Length < MinLength || password.Length > MaxLength)
        {
            errors.Add(LengthMessage);
        }

        if (!password.Any(char.IsLetter) || !password.Any(char.IsDigit))
        {
            errors.Add(CompositionMessage);
        }

        return errors;
    }
}
