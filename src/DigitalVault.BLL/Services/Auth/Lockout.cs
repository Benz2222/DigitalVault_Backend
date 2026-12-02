using DigitalVault.BLL.Interfaces;
using DigitalVault.DAL.Entities;

namespace DigitalVault.BLL.Services.Auth;

/// <summary>Account lockout shared by every place a secret can be guessed: password, second factor, re-authentication.</summary>
internal static class Lockout
{
    public const int MaxFailures = 5;
    public const int Minutes = 15;

    /// <summary>Records a failed guess; returns true when this failure locked the account.</summary>
    public static bool RegisterFailure(Authentication auth, DateTime now)
    {
        auth.FailedLoginCount++;
        if (auth.FailedLoginCount >= MaxFailures)
        {
            auth.LockedUntil = now.AddMinutes(Minutes);
            return true;
        }

        return false;
    }

    /// <summary>Clears a lock that has run out (and the counter with it). Returns true while the account is still locked.</summary>
    public static bool IsLocked(Authentication auth, DateTime now)
    {
        if (auth.LockedUntil is not { } until)
        {
            return false;
        }

        if (until > now)
        {
            return true;
        }

        auth.LockedUntil = null;
        auth.FailedLoginCount = 0;
        return false;
    }

    public static void Reset(Authentication auth)
    {
        auth.FailedLoginCount = 0;
        auth.LockedUntil = null;
    }
}

/// <summary>
/// Lockout of the second factor itself: wrong codes accumulate across login challenges and the disable flow (and for accounts
/// without a password). Only a correct code, or the lock running out, resets it - a password login or reset never does.
/// </summary>
internal static class FactorLockout
{
    /// <summary>Clears a lock that has run out (and the counter with it). Returns true while the factor is still locked.</summary>
    public static bool IsLocked(TwoFactorAuth factor, DateTime now)
    {
        if (factor.LockedUntil is not { } until)
        {
            return false;
        }

        if (until > now)
        {
            return true;
        }

        factor.LockedUntil = null;
        factor.FailedCount = 0;
        return false;
    }

    /// <summary>Records a wrong code; returns true when this failure locked the factor.</summary>
    public static bool RegisterFailure(TwoFactorAuth factor, DateTime now)
    {
        factor.FailedCount++;
        if (factor.FailedCount >= Lockout.MaxFailures)
        {
            factor.LockedUntil = now.AddMinutes(Lockout.Minutes);
            return true;
        }

        return false;
    }

    public static void Reset(TwoFactorAuth factor)
    {
        factor.FailedCount = 0;
        factor.LockedUntil = null;
    }
}

/// <summary>A password checked OUTSIDE the transaction (slow hash), to be re-validated inside it.</summary>
internal sealed record PasswordProof(bool HasPassword, string? VerifiedHash, bool Correct);

internal enum ReauthResult
{
    Ok,
    Invalid,
    Locked,
}

/// <summary>Re-authentication with the account password for sensitive changes; wrong guesses count toward the lockout.</summary>
internal static class Reauth
{
    public static async Task<PasswordProof> ProveAsync(
        Interfaces.IPasswordService passwords, DigitalVault.DAL.Repositories.Interfaces.IUserRepository users,
        int userId, string? password, CancellationToken ct)
    {
        var credentials = await users.GetCredentialsByIdAsync(userId, ct);
        if (credentials is null)
        {
            return new PasswordProof(false, null, true);
        }

        var check = passwords.Verify(credentials.PasswordHash, password ?? string.Empty);
        return new PasswordProof(true, credentials.PasswordHash, check != PasswordCheck.Failed && !string.IsNullOrEmpty(password));
    }

    /// <summary>Call inside the transaction with the tracked user (Authentication loaded).</summary>
    public static ReauthResult Apply(User user, PasswordProof proof, DateTime now, out bool lockedNow)
    {
        lockedNow = false;
        var auth = user.Authentication;
        if (!proof.HasPassword)
        {
            // The account had no password when we looked; if it has one now, make the caller try again.
            return auth is null ? ReauthResult.Ok : ReauthResult.Invalid;
        }

        if (auth is null || auth.PasswordHash != proof.VerifiedHash)
        {
            return ReauthResult.Invalid; // the password changed after it was verified
        }

        if (Lockout.IsLocked(auth, now))
        {
            return ReauthResult.Locked;
        }

        if (!proof.Correct)
        {
            lockedNow = Lockout.RegisterFailure(auth, now);
            return ReauthResult.Invalid;
        }

        return ReauthResult.Ok;
    }
}
