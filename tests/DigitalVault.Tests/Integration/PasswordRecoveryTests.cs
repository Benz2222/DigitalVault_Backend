using System.Net;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.Tests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.Tests.Integration;

/// <summary>Forgot / reset password through the real pipeline and PostgreSQL.</summary>
public sealed class PasswordRecoveryTests : AuthTestBase
{
    private const string NewPassword = "Brand-New-Password-Value-7";

    [Fact]
    public async Task Given_SignedInUser_When_ForgotAndReset_Then_AllSessionsDieNewPasswordWorksAndLockoutIsCleared()
    {
        var email = NewEmail();
        await RegisterVerifiedAsync(email);
        var tokens = await LoginOkAsync(email);
        for (var i = 0; i < 5; i++)
        {
            await LoginAsync(email, "Wrong-Password-1234567890");
        }

        Time.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync("/api/v1/auth/password/forgot", new { email = email.ToUpperInvariant() })).StatusCode);
        var code = Mail.LastCodeFor(email);

        var reset = await PostAsync("/api/v1/auth/password/reset", new { email, code, newPassword = NewPassword });

        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
        // The old access token is dead (stamp rotated) and so is the old refresh token (all sessions revoked).
        await AssertProblemAsync(await GetAsync("/api/v1/me", Access(tokens)), 401, "UNAUTHENTICATED");
        await AssertProblemAsync(await PostAsync("/api/v1/auth/refresh", new { refreshToken = Refresh(tokens) }), 401, "INVALID_REFRESH_TOKEN");
        await AssertProblemAsync(await LoginAsync(email, Password), 401, "INVALID_CREDENTIALS");
        await LoginOkAsync(email, NewPassword); // the 15-minute lockout was cleared by the reset

        var actions = await WithDbAsync(db => db.AuditLogs.Select(a => a.Action).ToListAsync());
        Assert.Contains("Auth.PasswordResetRequested", actions);
        Assert.Contains("Auth.PasswordReset", actions);
        Assert.Contains(Mail.Sent, m => m.ToAddress == email.ToLowerInvariant() && m.Subject.Contains("password was reset"));
        var revoked = await WithDbAsync(db => db.RefreshTokens.Where(t => t.RevokedReason == RefreshTokenRevokedReason.PasswordReset).CountAsync());
        Assert.Equal(1, revoked);
    }

    [Fact]
    public async Task Given_CodeUsedOnce_When_ResetAgain_Then_InvalidOtp()
    {
        var email = NewEmail();
        await RegisterVerifiedAsync(email);
        await PostAsync("/api/v1/auth/password/forgot", new { email });
        var code = Mail.LastCodeFor(email);
        await PostAsync("/api/v1/auth/password/reset", new { email, code, newPassword = NewPassword });

        var again = await PostAsync("/api/v1/auth/password/reset", new { email, code, newPassword = "Another-Password-Value-88" });

        await AssertProblemAsync(again, 400, "INVALID_OTP");
    }

    [Fact]
    public async Task Given_UnknownPendingLockedOrCoolingDown_When_Forgot_Then_204WithoutMailAndSameBody()
    {
        var known = NewEmail();
        await RegisterVerifiedAsync(known);
        var pending = NewEmail();
        await RegisterAsync(pending);
        var locked = NewEmail();
        await RegisterVerifiedAsync(locked);
        await WithDbAsync(async db =>
        {
            (await db.Users.SingleAsync(u => u.Email == locked.ToLower())).Status = UserStatus.Locked;
            await db.SaveChangesAsync();
        });
        var mailsBefore = Mail.Sent.Count;

        var unknownResponse = await PostAsync("/api/v1/auth/password/forgot", new { email = NewEmail() });
        var pendingResponse = await PostAsync("/api/v1/auth/password/forgot", new { email = pending });
        var lockedResponse = await PostAsync("/api/v1/auth/password/forgot", new { email = locked });
        Time.Advance(TimeSpan.FromMinutes(2));
        var knownResponse = await PostAsync("/api/v1/auth/password/forgot", new { email = known });

        foreach (var response in new[] { unknownResponse, pendingResponse, lockedResponse, knownResponse })
        {
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Equal(string.Empty, await response.Content.ReadAsStringAsync());
        }

        Assert.Equal(mailsBefore + 1, Mail.Sent.Count); // only the Active account got a code
        Assert.Equal(1, Mail.Sent.Count(m => m.Subject.Contains("password reset code")));

        // Cooldown: an immediate second request sends nothing but is still a plain 204.
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync("/api/v1/auth/password/forgot", new { email = known })).StatusCode);
        Assert.Equal(1, Mail.Sent.Count(m => m.Subject.Contains("password reset code")));
        // Every kind of request left a comparable audit entry (known and unknown alike).
        Assert.True(await WithDbAsync(db => db.AuditLogs.CountAsync(a => a.Action == "Auth.PasswordResetRequested")) >= 5);
    }

    [Fact]
    public async Task Given_BadInputs_When_Reset_Then_UniformInvalidOtpOrValidation()
    {
        var email = NewEmail();
        await RegisterVerifiedAsync(email);
        await PostAsync("/api/v1/auth/password/forgot", new { email });
        var right = Mail.LastCodeFor(email);
        var wrong = right == "000000" ? "111111" : "000000";

        var wrongCode = await PostAsync("/api/v1/auth/password/reset", new { email, code = wrong, newPassword = NewPassword });
        var unknown = await PostAsync("/api/v1/auth/password/reset", new { email = NewEmail(), code = wrong, newPassword = NewPassword });
        var pending = NewEmail();
        await RegisterAsync(pending);
        var pendingResponse = await PostAsync("/api/v1/auth/password/reset", new { email = pending, code = Mail.LastCodeFor(pending), newPassword = NewPassword });

        foreach (var response in new[] { wrongCode, unknown, pendingResponse })
        {
            await AssertProblemAsync(response, 400, "INVALID_OTP");
        }

        var a = await JsonAsync(wrongCode);
        var b = await JsonAsync(unknown);
        foreach (var field in new[] { "code", "title", "detail", "status" })
        {
            Assert.Equal(a.GetProperty(field).ToString(), b.GetProperty(field).ToString());
        }

        await AssertProblemAsync(await PostAsync("/api/v1/auth/password/reset", new { email, code = right, newPassword = "short1" }), 400, "VALIDATION_FAILED");
        await AssertProblemAsync(await PostAsync("/api/v1/auth/password/reset", new { email, code = "12", newPassword = NewPassword }), 400, "VALIDATION_FAILED");
        // The pending account was not activated by a reset.
        await AssertProblemAsync(await LoginAsync(pending), 401, "EMAIL_NOT_VERIFIED");
    }

    [Fact]
    public async Task Given_FiveWrongCodes_When_Reset_Then_EvenTheRightCodeIsRejected()
    {
        var email = NewEmail();
        await RegisterVerifiedAsync(email);
        await PostAsync("/api/v1/auth/password/forgot", new { email });
        var right = Mail.LastCodeFor(email);
        var wrong = right == "000000" ? "111111" : "000000";

        for (var i = 0; i < 5; i++)
        {
            await AssertProblemAsync(await PostAsync("/api/v1/auth/password/reset", new { email, code = wrong, newPassword = NewPassword }), 400, "INVALID_OTP");
        }

        await AssertProblemAsync(await PostAsync("/api/v1/auth/password/reset", new { email, code = right, newPassword = NewPassword }), 400, "INVALID_OTP");
        await LoginOkAsync(email); // password unchanged
    }

    [Fact]
    public async Task Given_ExpiredCode_When_Reset_Then_InvalidOtp()
    {
        var email = NewEmail();
        await RegisterVerifiedAsync(email);
        await PostAsync("/api/v1/auth/password/forgot", new { email });
        var code = Mail.LastCodeFor(email);

        Time.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));

        await AssertProblemAsync(await PostAsync("/api/v1/auth/password/reset", new { email, code, newPassword = NewPassword }), 400, "INVALID_OTP");
    }

    [Fact]
    public async Task Given_TwoFactorEnabled_When_ResetPassword_Then_TwoFactorStaysEnabled()
    {
        var email = NewEmail();
        var registered = await RegisterVerifiedAsync(email);
        var userId = registered.GetProperty("userId").GetInt32();
        await WithDbAsync(async db =>
        {
            db.TwoFactorAuths.Add(new TwoFactorAuth { UserId = userId, Method = TwoFactorMethod.Email, IsEnabled = true });
            await db.SaveChangesAsync();
        });
        await PostAsync("/api/v1/auth/password/forgot", new { email });

        var reset = await PostAsync("/api/v1/auth/password/reset", new { email, code = Mail.LastCodeFor(email), newPassword = NewPassword });

        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
        Assert.True(await WithDbAsync(db => db.TwoFactorAuths.AnyAsync(t => t.UserId == userId && t.IsEnabled)));
        // Signing in with the new password still needs the second factor.
        Assert.Equal(HttpStatusCode.Accepted, (await LoginAsync(email, NewPassword)).StatusCode);
    }

    [Fact]
    public async Task Given_GoogleOnlyAccount_When_Reset_Then_PasswordRowIsCreated()
    {
        var email = NewEmail();
        Google.Register("tok", new DigitalVault.BLL.Interfaces.GoogleIdentity("sub-reset", email.ToLowerInvariant(), true, "G User"));
        Assert.Equal(HttpStatusCode.OK, (await PostAsync("/api/v1/auth/google", new { idToken = "tok" })).StatusCode);
        Assert.False(await WithDbAsync(db => db.Authentications.AnyAsync(a => a.User.Email == email.ToLower())));
        await PostAsync("/api/v1/auth/password/forgot", new { email });

        var reset = await PostAsync("/api/v1/auth/password/reset", new { email, code = Mail.LastCodeFor(email), newPassword = NewPassword });

        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
        await LoginOkAsync(email, NewPassword);
    }
}
