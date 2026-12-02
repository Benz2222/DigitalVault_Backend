using System.Net;
using System.Text;
using System.Text.Json;
using DigitalVault.BLL.Interfaces;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.Tests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.JsonWebTokens;

namespace DigitalVault.Tests.Integration;

/// <summary>Enabling, using and disabling two-factor authentication, end to end.</summary>
public sealed class TwoFactorFlowTests : AuthTestBase
{
    private async Task<(string Email, int UserId)> VerifiedUserAsync()
    {
        var email = NewEmail();
        var registered = await RegisterVerifiedAsync(email);
        return (email, registered.GetProperty("userId").GetInt32());
    }

    [Fact]
    public async Task Given_Totp_When_SetupEnableLoginVerify_Then_WholeFlowWorksAndSecretIsNeverStoredInClear()
    {
        var (email, userId) = await VerifiedUserAsync();
        var tokens = await LoginOkAsync(email);

        // setup needs the password (the account has one)
        await AssertProblemAsync(await PostAsync("/api/v1/me/2fa/totp/setup", new { }, Access(tokens)), 400, "INVALID_PASSWORD");
        await AssertProblemAsync(await PostAsync("/api/v1/me/2fa/totp/setup", new { password = "Wrong-Password-1234567890" }, Access(tokens)), 400, "INVALID_PASSWORD");
        var setup = await PostAsync("/api/v1/me/2fa/totp/setup", new { password = Password }, Access(tokens));
        Assert.Equal(HttpStatusCode.OK, setup.StatusCode);
        var setupBody = await JsonAsync(setup);
        var uri = setupBody.GetProperty("otpauthUri").GetString()!;
        var manualKey = setupBody.GetProperty("manualKey").GetString()!;
        Assert.StartsWith("otpauth://totp/DigitalVault", uri);
        Assert.Contains($"secret={manualKey}", uri);
        var secret = TestBase32.Decode(manualKey);
        Assert.Equal(20, secret.Length);

        // pending, not enabled yet: login still works without a second factor
        var status = await JsonAsync(await GetAsync("/api/v1/me/2fa", Access(tokens)));
        Assert.False(status.GetProperty("enabled").GetBoolean());
        Assert.True(status.GetProperty("totpSetupPending").GetBoolean());
        await LoginOkAsync(email);

        // the stored value is an AES-GCM envelope, not the seed
        var stored = await WithDbAsync(db => db.TwoFactorAuths.SingleAsync(t => t.UserId == userId));
        Assert.Equal(TwoFactorMethod.Totp, stored.Method);
        Assert.False(stored.IsEnabled);
        Assert.Equal(2 + 12 + 16 + 20, stored.SecretEncrypted!.Length);
        Assert.False(ContainsSubsequence(stored.SecretEncrypted, secret), "the TOTP secret must not be stored in clear");
        Assert.False(ContainsSubsequence(stored.SecretEncrypted, Encoding.ASCII.GetBytes(manualKey)));

        // enable: wrong code rejected, right code returns 10 recovery codes + fresh tokens, old access token dies
        var wrong = TotpNow(secret) == "000000" ? "111111" : "000000";
        await AssertProblemAsync(await PostAsync("/api/v1/me/2fa/totp/enable", new { code = wrong }, Access(tokens)), 400, "INVALID_TWO_FACTOR_CODE");
        var enable = await PostAsync("/api/v1/me/2fa/totp/enable", new { code = TotpNow(secret) }, Access(tokens));
        Assert.Equal(HttpStatusCode.OK, enable.StatusCode);
        var enableBody = await JsonAsync(enable);
        var codes = enableBody.GetProperty("recoveryCodes").EnumerateArray().Select(c => c.GetString()!).ToList();
        Assert.Equal(10, codes.Count);
        Assert.Equal(10, codes.Distinct().Count());
        Assert.All(codes, c => Assert.Matches("^[A-Z2-9]{5}-[A-Z2-9]{5}$", c));
        var fresh = enableBody.GetProperty("tokens");
        await AssertProblemAsync(await GetAsync("/api/v1/me", Access(tokens)), 401, "UNAUTHENTICATED");
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/api/v1/me", Access(fresh))).StatusCode);
        Assert.DoesNotContain("manualKey", await (await GetAsync("/api/v1/me/2fa", Access(fresh))).Content.ReadAsStringAsync());

        // recovery codes are stored as hashes only
        var hashes = await WithDbAsync(db => db.TwoFactorRecoveryCodes.Where(c => c.UserId == userId).Select(c => c.CodeHash).ToListAsync());
        Assert.Equal(10, hashes.Count);
        Assert.All(hashes, h => Assert.Matches("^[0-9a-f]{64}$", h));
        Assert.DoesNotContain(hashes, h => codes.Any(c => h.Contains(c.Replace("-", ""), StringComparison.OrdinalIgnoreCase)));

        // sign in: 202 challenge, no tokens
        Time.Advance(TimeSpan.FromSeconds(30));
        var loginResponse = await LoginAsync(email);
        Assert.Equal(HttpStatusCode.Accepted, loginResponse.StatusCode);
        var raw = await loginResponse.Content.ReadAsStringAsync();
        Assert.DoesNotContain("accessToken", raw);
        Assert.DoesNotContain("refreshToken", raw);
        var challenge = JsonDocument.Parse(raw).RootElement.Clone();
        Assert.Equal("Totp", challenge.GetProperty("method").GetString());

        var verified = await VerifyTwoFactorAsync(challenge, TotpNow(secret));
        Assert.Equal(HttpStatusCode.OK, verified.StatusCode);
        var session = await JsonAsync(verified);
        var jwt = new JsonWebToken(Access(session));
        Assert.True(Guid.TryParseExact(jwt.GetClaim("sid").Value, "N", out var sid));
        Assert.Equal(1, await WithDbAsync(db => db.RefreshTokens.CountAsync(t => t.FamilyId == sid && t.RevokedAt == null)));
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/api/v1/me", Access(session))).StatusCode);

        var actions = await WithDbAsync(db => db.AuditLogs.Select(a => a.Action).ToListAsync());
        Assert.Contains("Auth.TwoFactorEnabled", actions);
        Assert.Contains("Auth.TwoFactorChallengeIssued", actions);
        Assert.Contains(Mail.Sent, m => m.Subject.Contains("Two-factor authentication is on"));
    }

    [Fact]
    public async Task Given_UsedTotpCode_When_ReplayedOnNewChallenge_Then_Rejected()
    {
        var (email, _) = await VerifiedUserAsync();
        var enrolled = await EnrollTotpAsync(email);
        var code = TotpNow(enrolled.Secret);

        var first = await LoginChallengeAsync(email);
        Assert.Equal(HttpStatusCode.OK, (await VerifyTwoFactorAsync(first, code)).StatusCode);

        var second = await LoginChallengeAsync(email);
        await AssertProblemAsync(await VerifyTwoFactorAsync(second, code), 401, "INVALID_TWO_FACTOR_CODE");
        // a previous step is also dead once a later one was used; the next step works
        await AssertProblemAsync(await VerifyTwoFactorAsync(second, TotpNow(enrolled.Secret, -1)), 401, "INVALID_TWO_FACTOR_CODE");
        Assert.Equal(HttpStatusCode.OK, (await VerifyTwoFactorAsync(second, TotpNow(enrolled.Secret, 1))).StatusCode);
    }

    [Fact]
    public async Task Given_PreviousStepCode_When_Verify_Then_AcceptedButTwoStepsAwayIsNot()
    {
        var (email, _) = await VerifiedUserAsync();
        var enrolled = await EnrollTotpAsync(email);
        var challenge = await LoginChallengeAsync(email);

        await AssertProblemAsync(await VerifyTwoFactorAsync(challenge, TotpNow(enrolled.Secret, -2)), 401, "INVALID_TWO_FACTOR_CODE");
        // Already burned one attempt above; the previous step (-1) is inside the window.
        Time.Advance(TimeSpan.FromSeconds(30)); // enrol left the clock one step ahead of the enable code
        Assert.Equal(HttpStatusCode.OK, (await VerifyTwoFactorAsync(challenge, TotpNow(enrolled.Secret, -1))).StatusCode);
    }

    [Fact]
    public async Task Given_CorrectCode_When_ChallengeUsedTwiceOrInParallel_Then_TokensIssuedExactlyOnce()
    {
        var (email, _) = await VerifiedUserAsync();
        var enrolled = await EnrollTotpAsync(email);
        var challenge = await LoginChallengeAsync(email);
        var code = TotpNow(enrolled.Secret);
        var liveBefore = await WithDbAsync(db => db.RefreshTokens.CountAsync(t => t.RevokedAt == null));

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => VerifyTwoFactorAsync(challenge, code)));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.DoesNotContain(responses, r => (int)r.StatusCode >= 500);
        foreach (var loser in responses.Where(r => r.StatusCode != HttpStatusCode.OK))
        {
            await AssertProblemAsync(loser, 401, "INVALID_TWO_FACTOR_CODE");
        }

        Assert.Equal(liveBefore + 1, await WithDbAsync(db => db.RefreshTokens.CountAsync(t => t.RevokedAt == null)));
        // sequential reuse of the consumed challenge
        await AssertProblemAsync(await VerifyTwoFactorAsync(challenge, TotpNow(enrolled.Secret, 1)), 401, "INVALID_TWO_FACTOR_CODE");
    }

    [Fact]
    public async Task Given_WrongCodesAcrossChallenges_When_Verify_Then_AccountLocksSoNewChallengesGiveNoExtraGuesses()
    {
        var (email, _) = await VerifiedUserAsync();
        var enrolled = await EnrollTotpAsync(email);
        var wrong = TotpNow(enrolled.Secret, 5) is "000000" ? "111111" : "000000";

        var first = await LoginChallengeAsync(email);
        for (var i = 0; i < 3; i++)
        {
            await AssertProblemAsync(await VerifyTwoFactorAsync(first, wrong), 401, "INVALID_TWO_FACTOR_CODE");
        }

        var second = await LoginChallengeAsync(email);
        for (var i = 0; i < 2; i++)
        {
            await AssertProblemAsync(await VerifyTwoFactorAsync(second, wrong), 401, "INVALID_TWO_FACTOR_CODE");
        }

        // five wrong codes in total: the second factor is locked. The right code no longer helps, on this challenge or on a
        // new one (a password login still starts a challenge: the lock is on the second factor, not on the password).
        await AssertProblemAsync(await VerifyTwoFactorAsync(second, TotpNow(enrolled.Secret)), 401, "ACCOUNT_LOCKED_OUT");
        var duringLock = await LoginChallengeAsync(email);
        await AssertProblemAsync(await VerifyTwoFactorAsync(duringLock, TotpNow(enrolled.Secret)), 401, "ACCOUNT_LOCKED_OUT");
        Assert.Contains("Auth.LockedOut", await WithDbAsync(db => db.AuditLogs.Select(a => a.Action).ToListAsync()));

        Time.Advance(TimeSpan.FromMinutes(16));
        var third = await LoginChallengeAsync(email);
        Assert.Equal(HttpStatusCode.OK, (await VerifyTwoFactorAsync(third, TotpNow(enrolled.Secret))).StatusCode);
    }

    [Fact]
    public async Task Given_FiveWrongCodesOnOneChallenge_When_RightCodeSent_Then_ChallengeIsDeadEvenWithoutAccountLock()
    {
        var (email, _) = await VerifiedUserAsync();
        var enrolled = await EnrollTotpAsync(email);
        var challenge = await LoginChallengeAsync(email);
        var wrong = TotpNow(enrolled.Secret) == "000000" ? "111111" : "000000";

        for (var i = 0; i < 4; i++)
        {
            await AssertProblemAsync(await VerifyTwoFactorAsync(challenge, wrong), 401, "INVALID_TWO_FACTOR_CODE");
        }

        // Keep the account lock out of the picture: only the per-challenge limit is under test here.
        await WithDbAsync(async db =>
        {
            (await db.Authentications.SingleAsync()).FailedLoginCount = 0;
            await db.SaveChangesAsync();
        });
        await AssertProblemAsync(await VerifyTwoFactorAsync(challenge, wrong), 401, "INVALID_TWO_FACTOR_CODE");

        await AssertProblemAsync(await VerifyTwoFactorAsync(challenge, TotpNow(enrolled.Secret)), 401, "INVALID_TWO_FACTOR_CODE");
        Assert.Equal(5, await WithDbAsync(db => db.LoginChallenges.Select(c => c.AttemptCount).SingleAsync()));
        Assert.Null(await WithDbAsync(db => db.Authentications.Select(a => a.LockedUntil).SingleAsync()));
    }

    [Fact]
    public async Task Given_FailedPasswordAttempts_When_LoginReachesSecondFactor_Then_CounterResetsOnlyAfterSuccess()
    {
        var (email, _) = await VerifiedUserAsync();
        var enrolled = await EnrollTotpAsync(email);
        for (var i = 0; i < 3; i++)
        {
            await LoginAsync(email, "Wrong-Password-1234567890");
        }

        var challenge = await LoginChallengeAsync(email);

        Assert.Equal(3, await WithDbAsync(db => db.Authentications.Select(a => a.FailedLoginCount).SingleAsync()));
        Assert.Equal(HttpStatusCode.OK, (await VerifyTwoFactorAsync(challenge, TotpNow(enrolled.Secret))).StatusCode);
        Assert.Equal(0, await WithDbAsync(db => db.Authentications.Select(a => a.FailedLoginCount).SingleAsync()));
    }

    [Fact]
    public async Task Given_RecoveryCode_When_Verify_Then_WorksOnceAndIsAudited()
    {
        var (email, userId) = await VerifiedUserAsync();
        var enrolled = await EnrollTotpAsync(email);
        var recovery = enrolled.RecoveryCodes[3];

        var first = await LoginChallengeAsync(email);
        Assert.Equal(HttpStatusCode.OK, (await VerifyTwoFactorAsync(first, recovery.ToLowerInvariant())).StatusCode);

        var second = await LoginChallengeAsync(email);
        await AssertProblemAsync(await VerifyTwoFactorAsync(second, recovery), 401, "INVALID_TWO_FACTOR_CODE");
        Assert.Equal(HttpStatusCode.OK, (await VerifyTwoFactorAsync(second, enrolled.RecoveryCodes[4].Replace("-", ""))).StatusCode);

        Assert.Equal(2, await WithDbAsync(db => db.TwoFactorRecoveryCodes.CountAsync(c => c.UserId == userId && c.UsedAt != null)));
        Assert.Equal(2, await WithDbAsync(db => db.AuditLogs.CountAsync(a => a.Action == "Auth.RecoveryCodeUsed")));
        var status = await JsonAsync(await GetAsync("/api/v1/me/2fa", Access(await LoginAfterAsync(email, enrolled))));
        Assert.Equal(8, status.GetProperty("recoveryCodesRemaining").GetInt32());
    }

    private async Task<JsonElement> LoginAfterAsync(string email, TotpEnrollment enrolled)
    {
        Time.Advance(TimeSpan.FromSeconds(30));
        var challenge = await LoginChallengeAsync(email);
        var response = await VerifyTwoFactorAsync(challenge, TotpNow(enrolled.Secret));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await JsonAsync(response);
    }

    [Fact]
    public async Task Given_UndecryptableSecret_When_VerifyTotp_Then_FailsClosedButRecoveryCodeStillWorks()
    {
        var (email, userId) = await VerifiedUserAsync();
        var enrolled = await EnrollTotpAsync(email);
        await WithDbAsync(async db =>
        {
            var row = await db.TwoFactorAuths.SingleAsync(t => t.UserId == userId);
            var tampered = row.SecretEncrypted!.ToArray();
            tampered[^1] ^= 0xFF; // tamper with the ciphertext
            row.SecretEncrypted = tampered;
            await db.SaveChangesAsync();
        });
        var challenge = await LoginChallengeAsync(email);

        await AssertProblemAsync(await VerifyTwoFactorAsync(challenge, TotpNow(enrolled.Secret)), 401, "INVALID_TWO_FACTOR_CODE");
        Assert.Equal(HttpStatusCode.OK, (await VerifyTwoFactorAsync(challenge, enrolled.RecoveryCodes[0])).StatusCode);
    }

    [Fact]
    public async Task Given_PasswordChangedAfterChallenge_When_Verify_Then_ChallengeIsInvalid()
    {
        var (email, _) = await VerifiedUserAsync();
        var enrolled = await EnrollTotpAsync(email);
        var challenge = await LoginChallengeAsync(email);
        var session = await LoginAfterAsync(email, enrolled);
        Time.Advance(TimeSpan.FromSeconds(30));

        var change = await PutAsync("/api/v1/me/password", new { currentPassword = Password, newPassword = "Totally-New-Password-123" }, Access(session));
        Assert.Equal(HttpStatusCode.OK, change.StatusCode);

        await AssertProblemAsync(await VerifyTwoFactorAsync(challenge, TotpNow(enrolled.Secret)), 401, "INVALID_TWO_FACTOR_CODE");
    }

    [Fact]
    public async Task Given_DisabledOrInactiveUser_When_Verify_Then_Invalid()
    {
        var (email, userId) = await VerifiedUserAsync();
        var enrolled = await EnrollTotpAsync(email);
        var challenge = await LoginChallengeAsync(email);
        await WithDbAsync(async db =>
        {
            (await db.Users.SingleAsync(u => u.UserId == userId)).Status = UserStatus.Disabled;
            await db.SaveChangesAsync();
        });

        await AssertProblemAsync(await VerifyTwoFactorAsync(challenge, TotpNow(enrolled.Secret)), 401, "INVALID_TWO_FACTOR_CODE");
    }

    [Fact]
    public async Task Given_UnknownChallenge_When_VerifyOrResend_Then_UniformErrorAnd204()
    {
        await AssertProblemAsync(await PostAsync("/api/v1/auth/2fa/verify", new { challengeId = "nope", code = "123456" }), 401, "INVALID_TWO_FACTOR_CODE");
        var before = Mail.Sent.Count;
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync("/api/v1/auth/2fa/resend", new { challengeId = "nope" })).StatusCode);
        Assert.Equal(before, Mail.Sent.Count);
        await AssertProblemAsync(await PostAsync("/api/v1/auth/2fa/verify", new { challengeId = "", code = "" }), 400, "VALIDATION_FAILED");
    }

    // ---------------- email method ----------------

    private async Task<(string Email, IReadOnlyList<string> Recovery, JsonElement Tokens)> EnrollEmailAsync()
    {
        var (email, _) = await VerifiedUserAsync();
        var tokens = await LoginOkAsync(email);
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync("/api/v1/me/2fa/email/setup", new { }, Access(tokens))).StatusCode);
        var enable = await PostAsync("/api/v1/me/2fa/email/enable", new { code = Mail.LastCodeFor(email) }, Access(tokens));
        Assert.Equal(HttpStatusCode.OK, enable.StatusCode);
        var body = await JsonAsync(enable);
        Time.Advance(TimeSpan.FromSeconds(61));
        return (email, body.GetProperty("recoveryCodes").EnumerateArray().Select(c => c.GetString()!).ToList(), body.GetProperty("tokens"));
    }

    [Fact]
    public async Task Given_EmailMethod_When_EnableLoginResendVerify_Then_CodeByEmailWorks()
    {
        var (email, recovery, _) = await EnrollEmailAsync();
        Assert.Equal(10, recovery.Count);

        var challenge = await LoginChallengeAsync(email);
        Assert.Equal("Email", challenge.GetProperty("method").GetString());
        var firstCode = Mail.LastCodeFor(email);
        var mailsAfterLogin = Mail.CountFor(email);

        // resend inside the cooldown sends nothing, after it sends a new code; always 204
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync("/api/v1/auth/2fa/resend", new { challengeId = challenge.GetProperty("challengeId").GetString() })).StatusCode);
        Assert.Equal(mailsAfterLogin, Mail.CountFor(email));
        Time.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync("/api/v1/auth/2fa/resend", new { challengeId = challenge.GetProperty("challengeId").GetString() })).StatusCode);
        Assert.Equal(mailsAfterLogin + 1, Mail.CountFor(email));
        var secondCode = Mail.LastCodeFor(email);

        if (firstCode != secondCode)
        {
            await AssertProblemAsync(await VerifyTwoFactorAsync(challenge, firstCode), 401, "INVALID_TWO_FACTOR_CODE"); // replaced
        }

        Assert.Equal(HttpStatusCode.OK, (await VerifyTwoFactorAsync(challenge, secondCode)).StatusCode);
    }

    [Fact]
    public async Task Given_EmailMethod_When_RecoveryCodeUsed_Then_SignedIn_AndResendOnTotpChallengeSendsNothing()
    {
        var (email, recovery, _) = await EnrollEmailAsync();
        var challenge = await LoginChallengeAsync(email);

        Assert.Equal(HttpStatusCode.OK, (await VerifyTwoFactorAsync(challenge, recovery[0])).StatusCode);

        var (totpEmail, _) = await VerifiedUserAsync();
        await EnrollTotpAsync(totpEmail);
        var totpChallenge = await LoginChallengeAsync(totpEmail);
        var before = Mail.Sent.Count;
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync("/api/v1/auth/2fa/resend", new { challengeId = totpChallenge.GetProperty("challengeId").GetString() })).StatusCode);
        Assert.Equal(before, Mail.Sent.Count);
    }

    [Fact]
    public async Task Given_EmailSetup_When_WrongCodeFiveTimes_Then_EnableIsLocked()
    {
        var (email, _) = await VerifiedUserAsync();
        var tokens = await LoginOkAsync(email);
        await PostAsync("/api/v1/me/2fa/email/setup", new { }, Access(tokens));
        var right = Mail.LastCodeFor(email);
        var wrong = right == "000000" ? "111111" : "000000";

        for (var i = 0; i < 5; i++)
        {
            await AssertProblemAsync(await PostAsync("/api/v1/me/2fa/email/enable", new { code = wrong }, Access(tokens)), 400, "INVALID_TWO_FACTOR_CODE");
        }

        await AssertProblemAsync(await PostAsync("/api/v1/me/2fa/email/enable", new { code = right }, Access(tokens)), 400, "INVALID_TWO_FACTOR_CODE");
        Assert.False(await WithDbAsync(db => db.TwoFactorAuths.AnyAsync()));
    }

    [Fact]
    public async Task Given_EnabledMethod_When_SetupAnother_Then_409AlreadyEnabled()
    {
        var (email, _) = await VerifiedUserAsync();
        var enrolled = await EnrollTotpAsync(email);
        var tokens = await LoginAfterAsync(email, enrolled);

        await AssertProblemAsync(await PostAsync("/api/v1/me/2fa/totp/setup", new { password = Password }, Access(tokens)), 409, "TWO_FACTOR_ALREADY_ENABLED");
        await AssertProblemAsync(await PostAsync("/api/v1/me/2fa/email/setup", new { }, Access(tokens)), 409, "TWO_FACTOR_ALREADY_ENABLED");
        await AssertProblemAsync(await PostAsync("/api/v1/me/2fa/email/enable", new { code = "123456" }, Access(tokens)), 409, "TWO_FACTOR_ALREADY_ENABLED");
        await AssertProblemAsync(await PostAsync("/api/v1/me/2fa/totp/enable", new { code = "123456" }, Access(tokens)), 409, "TWO_FACTOR_ALREADY_ENABLED");
    }

    // ---------------- disable ----------------

    [Fact]
    public async Task Given_TotpEnabled_When_Disable_Then_NeedsPasswordAndCodeAndReplacesSessions()
    {
        var (email, userId) = await VerifiedUserAsync();
        var enrolled = await EnrollTotpAsync(email);
        var session = await LoginAfterAsync(email, enrolled);
        Time.Advance(TimeSpan.FromSeconds(30));

        await AssertProblemAsync(await PostAsync("/api/v1/me/2fa/disable", new { password = "Wrong-Password-1234567890", code = TotpNow(enrolled.Secret) }, Access(session)), 400, "INVALID_PASSWORD");
        var wrongCode = TotpNow(enrolled.Secret) == "000000" ? "111111" : "000000";
        await AssertProblemAsync(await PostAsync("/api/v1/me/2fa/disable", new { password = Password, code = wrongCode }, Access(session)), 400, "INVALID_TWO_FACTOR_CODE");

        var disable = await PostAsync("/api/v1/me/2fa/disable", new { password = Password, code = TotpNow(enrolled.Secret) }, Access(session));

        Assert.Equal(HttpStatusCode.OK, disable.StatusCode);
        var fresh = await JsonAsync(disable);
        await AssertProblemAsync(await GetAsync("/api/v1/me", Access(session)), 401, "UNAUTHENTICATED");
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/api/v1/me", Access(fresh))).StatusCode);
        Assert.False(await WithDbAsync(db => db.TwoFactorAuths.AnyAsync(t => t.UserId == userId)));
        Assert.False(await WithDbAsync(db => db.TwoFactorRecoveryCodes.AnyAsync(c => c.UserId == userId)));
        await LoginOkAsync(email); // plain sign-in again
        Assert.Contains("Auth.TwoFactorDisabled", await WithDbAsync(db => db.AuditLogs.Select(a => a.Action).ToListAsync()));
        Assert.Contains(Mail.Sent, m => m.Subject.Contains("Two-factor authentication is off"));
    }

    [Fact]
    public async Task Given_WrongDisableAttempts_When_Repeated_Then_CountTowardLockoutAndRecoveryCodeDisables()
    {
        var (email, _) = await VerifiedUserAsync();
        var enrolled = await EnrollTotpAsync(email);
        var session = await LoginAfterAsync(email, enrolled);
        var wrong = TotpNow(enrolled.Secret, 4) == "000000" ? "111111" : "000000";

        for (var i = 0; i < 5; i++)
        {
            await AssertProblemAsync(await PostAsync("/api/v1/me/2fa/disable", new { password = Password, code = wrong }, Access(session)), 400, "INVALID_TWO_FACTOR_CODE");
        }

        var locked = await PostAsync("/api/v1/me/2fa/disable", new { password = Password, code = enrolled.RecoveryCodes[0] }, Access(session));
        await AssertProblemAsync(locked, 403, "ACCOUNT_LOCKED_OUT");

        Time.Advance(TimeSpan.FromMinutes(15) + TimeSpan.FromSeconds(5)); // lock over, access token still inside its clock skew
        Assert.Equal(HttpStatusCode.OK, (await PostAsync("/api/v1/me/2fa/disable", new { password = Password, code = enrolled.RecoveryCodes[0] }, Access(session))).StatusCode);
    }

    [Fact]
    public async Task Given_EmailMethod_When_RequestCodeAndDisable_Then_Disabled_AndRequestWithoutEmailMethodIs409()
    {
        var (email, _, tokens) = await EnrollEmailAsync();
        var (otherEmail, _) = await VerifiedUserAsync();
        var otherTokens = await LoginOkAsync(otherEmail);
        await AssertProblemAsync(await PostAsync("/api/v1/me/2fa/disable/request-code", new { }, Access(otherTokens)), 409, "TWO_FACTOR_NOT_ENABLED");
        await AssertProblemAsync(await PostAsync("/api/v1/me/2fa/disable", new { password = Password, code = "123456" }, Access(otherTokens)), 409, "TWO_FACTOR_NOT_ENABLED");

        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync("/api/v1/me/2fa/disable/request-code", new { }, Access(tokens))).StatusCode);
        var disable = await PostAsync("/api/v1/me/2fa/disable", new { password = Password, code = Mail.LastCodeFor(email) }, Access(tokens));

        Assert.Equal(HttpStatusCode.OK, disable.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(email)).StatusCode);
    }

    [Fact]
    public async Task Given_GoogleOnlyAccount_When_SetupTotp_Then_NoPasswordNeeded()
    {
        var email = NewEmail();
        Google.Register("g-tok", new GoogleIdentity("sub-2fa", email.ToLowerInvariant(), true, "Google Person"));
        var login = await JsonAsync(await PostAsync("/api/v1/auth/google", new { idToken = "g-tok" }));

        var setup = await PostAsync("/api/v1/me/2fa/totp/setup", new { }, Access(login));

        Assert.Equal(HttpStatusCode.OK, setup.StatusCode);
        Assert.True((await JsonAsync(setup)).TryGetProperty("manualKey", out _));
    }

    [Fact]
    public async Task Given_NoToken_When_CallingTwoFactorEndpoints_Then_401()
    {
        foreach (var path in new[] { "/api/v1/me/2fa/totp/setup", "/api/v1/me/2fa/totp/enable", "/api/v1/me/2fa/email/setup",
                                      "/api/v1/me/2fa/email/enable", "/api/v1/me/2fa/disable", "/api/v1/me/2fa/disable/request-code" })
        {
            await AssertProblemAsync(await PostAsync(path, new { code = "123456" }), 401, "UNAUTHENTICATED");
        }

        await AssertProblemAsync(await GetAsync("/api/v1/me/2fa"), 401, "UNAUTHENTICATED");
    }

    private static bool ContainsSubsequence(byte[] haystack, byte[] needle)
        => haystack.AsSpan().IndexOf(needle) >= 0;
}
