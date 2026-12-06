using DigitalVault.BLL.Interfaces;

namespace DigitalVault.BLL.Services.Auth;

/// <summary>
/// Texts of the authentication emails. Code mails contain the 6-digit code and nothing else sensitive; notice mails
/// contain no code and no numbers that look like one.
/// </summary>
internal static class Mails
{
    public static EmailMessage Verification(string to, string code) => new(to,
        "Verify your DigitalVault email",
        $"Your DigitalVault verification code is {code}. It expires in a few minutes. " +
        "If you did not create an account, ignore this message.");

    public static EmailMessage PasswordResetCode(string to, string code) => new(to,
        "Your DigitalVault password reset code",
        $"Your DigitalVault password reset code is {code}. It expires in a few minutes. " +
        "If you did not ask for it, ignore this message; your password has not been changed.");

    public static EmailMessage TwoFactorLoginCode(string to, string code) => new(to,
        "Your DigitalVault sign-in code",
        $"Your DigitalVault sign-in code is {code}. It expires in a few minutes. " +
        "If you did not try to sign in, change your password now.");

    public static EmailMessage TwoFactorSetupCode(string to, string code) => new(to,
        "Turn on two-factor authentication",
        $"Your DigitalVault code to turn on two-factor authentication is {code}. It expires in a few minutes. " +
        "If you did not ask for it, ignore this message.");

    public static EmailMessage TwoFactorDisableCode(string to, string code) => new(to,
        "Turn off two-factor authentication",
        $"Your DigitalVault code to turn off two-factor authentication is {code}. It expires in a few minutes. " +
        "If you did not ask for it, change your password now.");

    public static EmailMessage SetPasswordCode(string to, string code) => new(to,
        "Set a password for your DigitalVault account",
        $"Your DigitalVault code to set a password is {code}. It expires in a few minutes. " +
        "If you did not ask for it, ignore this message.");

    public static EmailMessage PasswordChangedNotice(string to) => new(to,
        "Your DigitalVault password was changed",
        "The password of your DigitalVault account was just changed and you were signed out of your other devices. " +
        "If this was not you, reset your password immediately and contact support.");

    public static EmailMessage PasswordResetNotice(string to) => new(to,
        "Your DigitalVault password was reset",
        "The password of your DigitalVault account was just reset and all devices were signed out. " +
        "If this was not you, reset your password again and contact support.");

    public static EmailMessage TwoFactorEnabledNotice(string to) => new(to,
        "Two-factor authentication is on",
        "Two-factor authentication was turned on for your DigitalVault account and your other devices were signed out. " +
        "If this was not you, reset your password immediately and contact support.");

    public static EmailMessage TwoFactorDisabledNotice(string to) => new(to,
        "Two-factor authentication is off",
        "Two-factor authentication was turned off for your DigitalVault account and your other devices were signed out. " +
        "If this was not you, reset your password immediately and contact support.");

    public static EmailMessage GoogleLinkedNotice(string to) => new(to,
        "A Google account was linked to your DigitalVault account",
        "A Google account with this email address was just linked to your DigitalVault account, so you can now sign in with Google. " +
        "If this was not you, reset your password immediately and contact support.");

    public static EmailMessage AdminAccountCreated(string to, string roleName, string setupCode) => new(to,
        "Your DigitalVault account has been created",
        $"An administrator created your DigitalVault account with the {roleName} role. " +
        $"Use the reset-password endpoint with code {setupCode} to set your password. It expires in a few minutes.");
}
