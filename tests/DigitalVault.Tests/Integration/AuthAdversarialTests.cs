using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using DigitalVault.BLL.Interfaces;
using DigitalVault.DAL.Entities;
using DigitalVault.Tests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DigitalVault.Tests.Integration;

/// <summary>
/// Adversarial pass over the Login feature: cross-user access, parallel use of one-time secrets, expiry boundaries,
/// lockout paths, session invalidation after every security change, second-factor bypass attempts, actor injection.
/// </summary>
public sealed class AuthAdversarialTests : AuthTestBase
{
    private const string Other = "Another-Strong-Password-77";

    private async Task<(string Email, int UserId)> VerifiedUserAsync()
    {
        var email = NewEmail();
        var registered = await RegisterVerifiedAsync(email);
        return (email, registered.GetProperty("userId").GetInt32());
    }

    private async Task<(IReadOnlyList<string> Recovery, JsonElement Tokens)> EnrollEmailAsync(string email)
    {
        var tokens = await LoginOkAsync(email);
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync("/api/v1/me/2fa/email/setup", new { }, Access(tokens))).StatusCode);
        var enable = await PostAsync("/api/v1/me/2fa/email/enable", new { code = Mail.LastCodeFor(email) }, Access(tokens));
        Assert.Equal(HttpStatusCode.OK, enable.StatusCode);
        var body = await JsonAsync(enable);
        Time.Advance(TimeSpan.FromSeconds(61));
        return (body.GetProperty("recoveryCodes").EnumerateArray().Select(c => c.GetString()!).ToList(), body.GetProperty("tokens"));
    }

    private async Task AssertSessionDeadAsync(JsonElement tokens)
    {
        await AssertProblemAsync(await GetAsync("/api/v1/me", Access(tokens)), 401, "UNAUTHENTICATED");
        await AssertProblemAsync(await PostAsync("/api/v1/auth/refresh", new { refreshToken = Refresh(tokens) }), 401, "INVALID_REFRESH_TOKEN");
    }

    private static string WrongCodeFor(string right) => right == "000000" ? "111111" : "000000";

    // ------------------------------------------------------------------ cross-user

    [Fact]
    public async Task Given_AnotherUsersValidTotpCode_When_VerifyOnMyChallenge_Then_Rejected()
    {
        var (aliceMail, _) = await VerifiedUserAsync();
        var (bobMail, _) = await VerifiedUserAsync();
        var alice = await EnrollTotpAsync(aliceMail);
        var bob = await EnrollTotpAsync(bobMail);
        var challenge = await LoginChallengeAsync(aliceMail);

        // Bob's code is correct for Bob's authenticator, but the challenge belongs to Alice.
        await AssertProblemAsync(await VerifyTwoFactorAsync(challenge, TotpNow(bob.Secret)), 401, "INVALID_TWO_FACTOR_CODE");
        Assert.Equal(HttpStatusCode.OK, (await VerifyTwoFactorAsync(challenge, TotpNow(alice.Secret))).StatusCode);
        // and Bob's recovery code does not work on Alice's challenge either
        var challenge2 = await LoginChallengeAsync(aliceMail);
        await AssertProblemAsync(await VerifyTwoFactorAsync(challenge2, bob.RecoveryCodes[0]), 401, "INVALID_TWO_FACTOR_CODE");
    }

    [Fact]
    public async Task Given_TwoUsers_When_ListAndRevokeSessions_Then_NoLeakAndNoAuditForForeignSession()
    {
        var (aliceMail, aliceId) = await VerifiedUserAsync();
        var (bobMail, _) = await VerifiedUserAsync();
        var alice = await LoginOkAsync(aliceMail);
        var bob = await LoginOkAsync(bobMail);
        var aliceSession = (await JsonAsync(await GetAsync("/api/v1/me/sessions", Access(alice)))).EnumerateArray().Single().GetProperty("id").GetString()!;

        var bobList = await JsonAsync(await GetAsync("/api/v1/me/sessions", Access(bob)));
        Assert.DoesNotContain(bobList.EnumerateArray(), s => s.GetProperty("id").GetString() == aliceSession);

        var revoke = await DeleteAsync($"/api/v1/me/sessions/{aliceSession}", Access(bob));
        await AssertProblemAsync(revoke, 404, "NOT_FOUND");
        Assert.Equal(0, await WithDbAsync(db => db.AuditLogs.CountAsync(a => a.Action == "Auth.SessionRevoked")));
        Assert.Equal(HttpStatusCode.OK, (await PostAsync("/api/v1/auth/refresh", new { refreshToken = Refresh(alice) })).StatusCode);
        _ = aliceId;
    }

    [Fact]
    public async Task Given_ParallelRevokeOfSameSession_When_Delete_Then_NoServerError()
    {
        var (email, _) = await VerifiedUserAsync();
        var keep = await LoginOkAsync(email);
        var victim = await LoginOkAsync(email);
        var victimId = (await JsonAsync(await GetAsync("/api/v1/me/sessions", Access(keep)))).EnumerateArray()
            .Single(s => !s.GetProperty("isCurrent").GetBoolean()).GetProperty("id").GetString();

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => DeleteAsync($"/api/v1/me/sessions/{victimId}", Access(keep))));

        Assert.DoesNotContain(responses, r => (int)r.StatusCode >= 500);
        Assert.True(responses.Count(r => r.StatusCode == HttpStatusCode.NoContent) >= 1);
        Assert.All(responses.Where(r => r.StatusCode != HttpStatusCode.NoContent), r => Assert.Equal(HttpStatusCode.NotFound, r.StatusCode));
        await AssertProblemAsync(await PostAsync("/api/v1/auth/refresh", new { refreshToken = Refresh(victim) }), 401, "INVALID_REFRESH_TOKEN");
    }

    // ------------------------------------------------------------------ concurrency on one-time secrets

    [Fact]
    public async Task Given_OneRecoveryCode_When_UsedInParallelOnDifferentChallenges_Then_ExactlyOneSignsIn()
    {
        var (email, userId) = await VerifiedUserAsync();
        var enrolled = await EnrollTotpAsync(email);
        var challenges = new List<JsonElement>();
        for (var i = 0; i < 4; i++)
        {
            challenges.Add(await LoginChallengeAsync(email));
        }

        var responses = await Task.WhenAll(challenges.Select(c => VerifyTwoFactorAsync(c, enrolled.RecoveryCodes[0])));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.DoesNotContain(responses, r => (int)r.StatusCode >= 500);
        Assert.Equal(1, await WithDbAsync(db => db.TwoFactorRecoveryCodes.CountAsync(c => c.UserId == userId && c.UsedAt != null)));
        Assert.Equal(1, await WithDbAsync(db => db.AuditLogs.CountAsync(a => a.Action == "Auth.RecoveryCodeUsed")));
    }

    [Fact]
    public async Task Given_OneTotpStep_When_UsedInParallelOnDifferentChallenges_Then_ExactlyOneSignsIn()
    {
        var (email, _) = await VerifiedUserAsync();
        var enrolled = await EnrollTotpAsync(email);
        var challenges = new List<JsonElement>();
        for (var i = 0; i < 4; i++)
        {
            challenges.Add(await LoginChallengeAsync(email));
        }

        var code = TotpNow(enrolled.Secret);
        var responses = await Task.WhenAll(challenges.Select(c => VerifyTwoFactorAsync(c, code)));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.DoesNotContain(responses, r => (int)r.StatusCode >= 500);
    }

    [Fact]
    public async Task Given_EmailCode_When_UsedInParallelOnOneChallenge_Then_OneSessionAndOneAuditRow()
    {
        var (email, _) = await VerifiedUserAsync();
        await EnrollEmailAsync(email);
        var challenge = await LoginChallengeAsync(email);
        var code = Mail.LastCodeFor(email);
        var loginAudit = await WithDbAsync(db => db.AuditLogs.CountAsync(a => a.Action == "Auth.LoginSucceeded"));
        var liveBefore = await WithDbAsync(db => db.RefreshTokens.CountAsync(t => t.RevokedAt == null));

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => VerifyTwoFactorAsync(challenge, code)));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.DoesNotContain(responses, r => (int)r.StatusCode >= 500);
        Assert.Equal(liveBefore + 1, await WithDbAsync(db => db.RefreshTokens.CountAsync(t => t.RevokedAt == null)));
        Assert.Equal(loginAudit + 1, await WithDbAsync(db => db.AuditLogs.CountAsync(a => a.Action == "Auth.LoginSucceeded")));
    }

    [Fact]
    public async Task Given_OneResetCode_When_UsedInParallelWithDifferentPasswords_Then_OneWinsAndAuditedOnce()
    {
        var (email, _) = await VerifiedUserAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync("/api/v1/auth/password/forgot", new { email })).StatusCode);
        var code = Mail.LastCodeFor(email);
        var passwords = Enumerable.Range(0, 5).Select(i => $"Parallel-Reset-Password-{i}-x9").ToArray();

        var responses = await Task.WhenAll(passwords.Select(p => PostAsync("/api/v1/auth/password/reset", new { email, code, newPassword = p })));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.NoContent));
        Assert.DoesNotContain(responses, r => (int)r.StatusCode >= 500);
        foreach (var loser in responses.Where(r => r.StatusCode != HttpStatusCode.NoContent))
        {
            await AssertProblemAsync(loser, 400, "INVALID_OTP");
        }

        Assert.Equal(1, await WithDbAsync(db => db.AuditLogs.CountAsync(a => a.Action == "Auth.PasswordReset")));
        var working = 0;
        foreach (var p in passwords)
        {
            if ((await LoginAsync(email, p)).StatusCode == HttpStatusCode.OK) working++;
        }

        Assert.Equal(1, working);
    }

    [Fact]
    public async Task Given_TwoParallelPasswordChanges_When_Sent_Then_NoServerErrorAndOneNewPasswordWins()
    {
        var (email, _) = await VerifiedUserAsync();
        var tokens = await LoginOkAsync(email);
        var targets = new[] { "Parallel-Change-Password-A-1x", "Parallel-Change-Password-B-2x" };

        var responses = await Task.WhenAll(targets.Select(p =>
            PutAsync("/api/v1/me/password", new { currentPassword = Password, newPassword = p }, Access(tokens))));

        Assert.DoesNotContain(responses, r => (int)r.StatusCode >= 500);
        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        await AssertProblemAsync(await LoginAsync(email, Password), 401, "INVALID_CREDENTIALS");
        var working = 0;
        foreach (var p in targets)
        {
            if ((await LoginAsync(email, p)).StatusCode == HttpStatusCode.OK) working++;
        }

        Assert.Equal(1, working);
    }

    [Fact]
    public async Task Given_TotpEnableCodeUsedTwiceInParallel_When_Enable_Then_OneEnabledAndTenRecoveryCodes()
    {
        var (email, userId) = await VerifiedUserAsync();
        var tokens = await LoginOkAsync(email);
        var setup = await JsonAsync(await PostAsync("/api/v1/me/2fa/totp/setup", new { password = Password }, Access(tokens)));
        var secret = TestBase32.Decode(setup.GetProperty("manualKey").GetString()!);
        var code = TotpNow(secret);

        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
            PostAsync("/api/v1/me/2fa/totp/enable", new { code }, Access(tokens))));

        Assert.DoesNotContain(responses, r => (int)r.StatusCode >= 500);
        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(10, await WithDbAsync(db => db.TwoFactorRecoveryCodes.CountAsync(c => c.UserId == userId)));
        Assert.Equal(1, await WithDbAsync(db => db.TwoFactorAuths.CountAsync(t => t.UserId == userId && t.IsEnabled)));
    }

    // ------------------------------------------------------------------ session invalidation after each security change

    [Fact]
    public async Task Given_TwoSessions_When_PasswordChanged_Then_BothOldSessionsDie()
    {
        var (email, _) = await VerifiedUserAsync();
        var a = await LoginOkAsync(email);
        var b = await LoginOkAsync(email);

        var change = await PutAsync("/api/v1/me/password", new { currentPassword = Password, newPassword = Other }, Access(a));

        Assert.Equal(HttpStatusCode.OK, change.StatusCode);
        await AssertSessionDeadAsync(a);
        await AssertSessionDeadAsync(b);
        var fresh = await JsonAsync(change);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/api/v1/me", Access(fresh))).StatusCode);
    }

    [Fact]
    public async Task Given_TwoSessions_When_TotpEnabledThenDisabled_Then_EveryEarlierSessionDiesAtBothSteps()
    {
        var (email, _) = await VerifiedUserAsync();
        var other = await LoginOkAsync(email);
        var enrolled = await EnrollTotpAsync(email); // signs in internally and enables
        // sessions created before enabling cannot survive it (a pre-2FA refresh token must not skip the second factor)
        await AssertSessionDeadAsync(other);

        var afterEnable = enrolled.Tokens;
        var second = await LoginChallengeAsync(email);
        var secondSession = await JsonAsync(await VerifyTwoFactorAsync(second, enrolled.RecoveryCodes[1]));

        var disable = await PostAsync("/api/v1/me/2fa/disable", new { password = Password, code = enrolled.RecoveryCodes[0] }, Access(afterEnable));
        Assert.Equal(HttpStatusCode.OK, disable.StatusCode);
        await AssertSessionDeadAsync(afterEnable);
        await AssertSessionDeadAsync(secondSession);
    }

    [Fact]
    public async Task Given_EmailMethod_When_Enabled_Then_PreviousSessionsDie()
    {
        var (email, _) = await VerifiedUserAsync();
        var before = await LoginOkAsync(email);
        await EnrollEmailAsync(email);
        await AssertSessionDeadAsync(before);
    }

    [Fact]
    public async Task Given_GoogleOnlyAccountWithTwoSessions_When_PasswordSet_Then_BothDieAndPasswordWorks()
    {
        var email = NewEmail();
        Google.Register("g-set", new GoogleIdentity("sub-set", email.ToLowerInvariant(), true, "G"));
        var a = await JsonAsync(await PostAsync("/api/v1/auth/google", new { idToken = "g-set" }));
        var b = await JsonAsync(await PostAsync("/api/v1/auth/google", new { idToken = "g-set" }));
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync("/api/v1/me/password/request-code", new { }, Access(a))).StatusCode);

        var set = await PostAsync("/api/v1/me/password", new { code = Mail.LastCodeFor(email), newPassword = Password }, Access(a));

        Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        await AssertSessionDeadAsync(a);
        await AssertSessionDeadAsync(b);
        await LoginOkAsync(email);
    }

    [Fact]
    public async Task Given_PendingTotpChallenge_When_TwoFactorDisabledElsewhere_Then_ChallengeCannotBeCompleted()
    {
        var (email, _) = await VerifiedUserAsync();
        var enrolled = await EnrollTotpAsync(email);
        var stale = await LoginChallengeAsync(email);
        var disable = await PostAsync("/api/v1/me/2fa/disable", new { password = Password, code = enrolled.RecoveryCodes[0] }, Access(enrolled.Tokens));
        Assert.Equal(HttpStatusCode.OK, disable.StatusCode);

        await AssertProblemAsync(await VerifyTwoFactorAsync(stale, enrolled.RecoveryCodes[1]), 401, "INVALID_TWO_FACTOR_CODE");
    }

    // ------------------------------------------------------------------ second-factor bypass attempts

    [Fact]
    public async Task Given_TwoFactorUser_When_PasswordResetFlow_Then_NoTokensAreIssuedAndLoginStillChallenges()
    {
        var (email, _) = await VerifiedUserAsync();
        await EnrollTotpAsync(email);
        Time.Advance(TimeSpan.FromSeconds(61));
        await PostAsync("/api/v1/auth/password/forgot", new { email });

        var reset = await PostAsync("/api/v1/auth/password/reset", new { email, code = Mail.LastCodeFor(email), newPassword = Other });

        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
        Assert.Empty(await reset.Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.Accepted, (await LoginAsync(email, Other)).StatusCode);
    }

    [Fact]
    public async Task Given_PasswordResetCode_When_UsedAsLoginSecondFactorAndViceVersa_Then_PurposeIsBound()
    {
        var (email, _) = await VerifiedUserAsync();
        await EnrollEmailAsync(email);
        var challenge = await LoginChallengeAsync(email);
        var loginCode = Mail.LastCodeFor(email);
        Time.Advance(TimeSpan.FromSeconds(61));
        await PostAsync("/api/v1/auth/password/forgot", new { email });
        var resetCode = Mail.LastCodeFor(email);
        Assert.NotEqual(loginCode, resetCode);

        await AssertProblemAsync(await VerifyTwoFactorAsync(challenge, resetCode), 401, "INVALID_TWO_FACTOR_CODE");
        await AssertProblemAsync(
            await PostAsync("/api/v1/auth/password/reset", new { email, code = loginCode, newPassword = Other }), 400, "INVALID_OTP");
        Assert.Equal(HttpStatusCode.OK, (await VerifyTwoFactorAsync(challenge, loginCode)).StatusCode);
    }

    [Fact]
    public async Task Given_EmailVerificationCode_When_UsedAsSetupCode_Then_Rejected()
    {
        var email = NewEmail();
        await RegisterAsync(email);
        var verificationCode = Mail.LastCodeFor(email);
        await VerifyAsync(email);
        var tokens = await LoginOkAsync(email);

        await PostAsync("/api/v1/me/2fa/email/setup", new { }, Access(tokens));
        var setupCode = Mail.LastCodeFor(email);
        if (setupCode != verificationCode)
        {
            await AssertProblemAsync(await PostAsync("/api/v1/me/2fa/email/enable", new { code = verificationCode }, Access(tokens)),
                400, "INVALID_TWO_FACTOR_CODE");
        }
    }

    [Fact]
    public async Task Given_LockedTwoFactorAccount_When_LoginWithRightPassword_Then_LockedAndNoChallengeCreated()
    {
        var (email, userId) = await VerifiedUserAsync();
        await EnrollTotpAsync(email);
        for (var i = 0; i < 5; i++)
        {
            await LoginAsync(email, "Wrong-Password-1234567890");
        }

        var before = await WithDbAsync(db => db.LoginChallenges.CountAsync(c => c.UserId == userId));
        await AssertProblemAsync(await LoginAsync(email), 401, "ACCOUNT_LOCKED_OUT");
        Assert.Equal(before, await WithDbAsync(db => db.LoginChallenges.CountAsync(c => c.UserId == userId)));
        Assert.Equal(0, Mail.Sent.Count(m => m.Subject.Contains("sign-in", StringComparison.OrdinalIgnoreCase) && m.ToAddress == email.ToLowerInvariant()));
    }

    [Fact]
    public async Task Given_ExistingGoogleLinkOnTotpAccount_When_GoogleLoginWithUnverifiedEmailOrBadToken_Then_NoChallengeNoTokens()
    {
        var (email, _) = await VerifiedUserAsync();
        Google.Register("lnk", new GoogleIdentity("sub-lnk", email.ToLowerInvariant(), true, "G"));
        Assert.Equal(HttpStatusCode.OK, (await PostAsync("/api/v1/auth/google", new { idToken = "lnk" })).StatusCode);
        await EnrollTotpAsync(email);
        Google.Register("lnk-unverified", new GoogleIdentity("sub-lnk", email.ToLowerInvariant(), false, "G"));

        await AssertProblemAsync(await PostAsync("/api/v1/auth/google", new { idToken = "lnk-unverified" }), 401, "INVALID_GOOGLE_TOKEN");
        var good = await PostAsync("/api/v1/auth/google", new { idToken = "lnk" });
        Assert.Equal(HttpStatusCode.Accepted, good.StatusCode);
        Assert.False((await JsonAsync(good)).TryGetProperty("accessToken", out _));
    }

    // ------------------------------------------------------------------ Google takeover

    [Fact]
    public async Task Given_SubjectLinkedToAlice_When_TokenCarriesBobsEmail_Then_SignsInAsAliceAndBobIsUntouched()
    {
        var (aliceMail, aliceId) = await VerifiedUserAsync();
        var (bobMail, bobId) = await VerifiedUserAsync();
        Google.Register("a1", new GoogleIdentity("sub-alice", aliceMail.ToLowerInvariant(), true, "A"));
        Assert.Equal(HttpStatusCode.OK, (await PostAsync("/api/v1/auth/google", new { idToken = "a1" })).StatusCode);
        Google.Register("a2", new GoogleIdentity("sub-alice", bobMail.ToLowerInvariant(), true, "A"));

        var response = await PostAsync("/api/v1/auth/google", new { idToken = "a2" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(aliceId, (await JsonAsync(response)).GetProperty("user").GetProperty("id").GetInt32());
        Assert.Equal(0, await WithDbAsync(db => db.ExternalLogins.CountAsync(l => l.UserId == bobId)));
    }

    [Fact]
    public async Task Given_LinkedAccountThatBecomesLocked_When_GoogleLogin_Then_AccountDisabled()
    {
        var (email, userId) = await VerifiedUserAsync();
        Google.Register("lk", new GoogleIdentity("sub-lk", email.ToLowerInvariant(), true, "G"));
        Assert.Equal(HttpStatusCode.OK, (await PostAsync("/api/v1/auth/google", new { idToken = "lk" })).StatusCode);
        await WithDbAsync(async db =>
        {
            var u = await db.Users.SingleAsync(x => x.UserId == userId);
            u.Status = DigitalVault.DAL.Enums.UserStatus.Locked;
            await db.SaveChangesAsync();
        });

        await AssertProblemAsync(await PostAsync("/api/v1/auth/google", new { idToken = "lk" }), 401, "ACCOUNT_DISABLED");
    }

    [Fact]
    public async Task Given_OversizedSubjectOrUnverifiedEmailOrBlankSubject_When_GoogleLogin_Then_401AndNothingCreated()
    {
        Google.Register("long", new GoogleIdentity(new string('s', 256), NewEmail().ToLowerInvariant(), true, "G"));
        Google.Register("blank", new GoogleIdentity("  ", NewEmail().ToLowerInvariant(), true, "G"));
        Google.Register("noemail", new GoogleIdentity("sub-ne", "not-an-email", true, "G"));
        foreach (var token in new[] { "long", "blank", "noemail" })
        {
            await AssertProblemAsync(await PostAsync("/api/v1/auth/google", new { idToken = token }), 401, "INVALID_GOOGLE_TOKEN");
        }

        Assert.Equal(0, await WithDbAsync(db => db.Users.CountAsync()));
    }

    // ------------------------------------------------------------------ expiry boundaries

    [Fact]
    public async Task Given_LoginChallenge_When_ExactlyFiveMinutesVersusJustUnder_Then_BoundaryIsExclusive()
    {
        var (email, _) = await VerifiedUserAsync();
        var enrolled = await EnrollTotpAsync(email);
        var justUnder = await LoginChallengeAsync(email);
        var atBoundary = await LoginChallengeAsync(email);

        Time.Advance(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.OK, (await VerifyTwoFactorAsync(justUnder, enrolled.RecoveryCodes[0])).StatusCode);
        Time.Advance(TimeSpan.FromSeconds(1));
        await AssertProblemAsync(await VerifyTwoFactorAsync(atBoundary, enrolled.RecoveryCodes[1]), 401, "INVALID_TWO_FACTOR_CODE");
    }

    [Fact]
    public async Task Given_EmailVerificationCode_When_ExactlyAtExpiryVersusJustBefore_Then_BoundaryIsExclusive()
    {
        var early = NewEmail();
        var late = NewEmail();
        await RegisterAsync(early);
        await RegisterAsync(late);
        var earlyCode = Mail.LastCodeFor(early);
        var lateCode = Mail.LastCodeFor(late);

        Time.Advance(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync("/api/v1/auth/verify-email", new { email = early, code = earlyCode })).StatusCode);
        Time.Advance(TimeSpan.FromSeconds(1));
        await AssertProblemAsync(await PostAsync("/api/v1/auth/verify-email", new { email = late, code = lateCode }), 400, "INVALID_OTP");
    }

    [Fact]
    public async Task Given_LockedAccount_When_FifteenMinutesMinusOneSecondThenExactly_Then_UnlocksOnlyAtTheBoundary()
    {
        var (email, _) = await VerifiedUserAsync();
        for (var i = 0; i < 5; i++)
        {
            await LoginAsync(email, "Wrong-Password-1234567890");
        }

        Time.Advance(TimeSpan.FromMinutes(15) - TimeSpan.FromSeconds(1));
        await AssertProblemAsync(await LoginAsync(email), 401, "ACCOUNT_LOCKED_OUT");
        Time.Advance(TimeSpan.FromSeconds(1));
        await LoginOkAsync(email);
    }

    [Fact]
    public async Task Given_RefreshToken_When_RefreshedExactlyAtExpiry_Then_Rejected()
    {
        var (email, _) = await VerifiedUserAsync();
        var tokens = await LoginOkAsync(email);
        var expires = tokens.GetProperty("refreshTokenExpiresAt").GetDateTime().ToUniversalTime();

        Time.Set(expires.AddSeconds(-1));
        var ok = await PostAsync("/api/v1/auth/refresh", new { refreshToken = Refresh(tokens) });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var second = await LoginOkAsync(email); // a second, separate session to test the exact boundary
        Time.Set(second.GetProperty("refreshTokenExpiresAt").GetDateTime().ToUniversalTime());
        await AssertProblemAsync(await PostAsync("/api/v1/auth/refresh", new { refreshToken = Refresh(second) }), 401, "INVALID_REFRESH_TOKEN");
    }

    // ------------------------------------------------------------------ lockout through re-authentication paths

    [Fact]
    public async Task Given_FiveWrongPasswordsOnTotpSetup_When_SetupWithRightPasswordOrLogin_Then_LockedBothWays()
    {
        var (email, _) = await VerifiedUserAsync();
        var tokens = await LoginOkAsync(email);
        for (var i = 0; i < 5; i++)
        {
            await AssertProblemAsync(
                await PostAsync("/api/v1/me/2fa/totp/setup", new { password = "Wrong-Password-1234567890" }, Access(tokens)), 400, "INVALID_PASSWORD");
        }

        await AssertProblemAsync(await PostAsync("/api/v1/me/2fa/totp/setup", new { password = Password }, Access(tokens)), 403, "ACCOUNT_LOCKED_OUT");
        await AssertProblemAsync(await LoginAsync(email), 401, "ACCOUNT_LOCKED_OUT");
        Assert.Equal(0, await WithDbAsync(db => db.TwoFactorAuths.CountAsync()));
    }

        // ------------------------------------------------------------------ injected actor/role, malformed and oversized input

    [Fact]
    public async Task Given_ForeignIdsAndRolesInBodies_When_CallingMeEndpoints_Then_OnlyTheCallerChanges()
    {
        var (aliceMail, aliceId) = await VerifiedUserAsync();
        var (bobMail, bobId) = await VerifiedUserAsync();
        var alice = await LoginOkAsync(aliceMail);

        var update = await PutAsync("/api/v1/me",
            new { fullName = "Renamed", phone = "+84 123 456", userId = bobId, id = bobId, email = "hijack@example.test", roles = new[] { "Admin" }, role = "Admin" },
            Access(alice));
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        var change = await PutAsync("/api/v1/me/password",
            new { currentPassword = Password, newPassword = Other, userId = bobId }, Access(alice));
        Assert.Equal(HttpStatusCode.OK, change.StatusCode);

        var bob = await WithDbAsync(db => db.Users.Include(u => u.Roles).SingleAsync(u => u.UserId == bobId));
        Assert.NotEqual("Renamed", bob.FullName);
        Assert.Equal(bobMail.ToLowerInvariant(), bob.Email);
        await LoginOkAsync(bobMail); // Bob's password is unchanged
        var aliceRow = await WithDbAsync(db => db.Users.Include(u => u.Roles).SingleAsync(u => u.UserId == aliceId));
        Assert.Equal(aliceMail.ToLowerInvariant(), aliceRow.Email);
        Assert.Equal(["Owner"], aliceRow.Roles.Select(r => r.RoleName).ToArray());
    }

    [Fact]
    public async Task Given_StatusAndRoleInRegisterBody_When_Register_Then_StillPendingOwner()
    {
        var email = NewEmail();
        var response = await PostAsync("/api/v1/auth/register",
            new { fullName = "Sneaky", email, password = Password, status = "Active", emailConfirmed = true, roles = new[] { "Admin" }, userId = 1 });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("PendingVerification", (await JsonAsync(response)).GetProperty("status").GetString());
        await AssertProblemAsync(await LoginAsync(email), 401, "EMAIL_NOT_VERIFIED");
        var user = await WithDbAsync(db => db.Users.Include(u => u.Roles).SingleAsync(u => u.Email == email.ToLower()));
        Assert.Equal(["Owner"], user.Roles.Select(r => r.RoleName).ToArray());
    }

    private async Task<HttpResponseMessage> RawPostAsync(string path, string body, string contentType = "application/json", string? bearer = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(body, Encoding.UTF8) };
        request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        if (bearer is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        return await Client.SendAsync(request);
    }

    [Fact]
    public async Task Given_OversizedBodiesAndWrongContentTypes_When_PublicEndpoint_Then_4xxNeverServerError()
    {
        var huge = new string('a', 6 * 1024 * 1024);
        var big = await RawPostAsync("/api/v1/auth/login", $"{{\"email\":\"a@b.test\",\"password\":\"{huge}\"}}");
        Assert.InRange((int)big.StatusCode, 400, 499);

        var longPassword = await LoginAsync(NewEmail(), new string('p', 129));
        await AssertProblemAsync(longPassword, 400, "VALIDATION_FAILED");
        var longEmail = await LoginAsync(new string('e', 300) + "@example.test");
        Assert.InRange((int)longEmail.StatusCode, 400, 499);

        var text = await RawPostAsync("/api/v1/auth/login", "email=a&password=b", "text/plain");
        Assert.InRange((int)text.StatusCode, 400, 499);
        var form = await RawPostAsync("/api/v1/auth/login", "email=a&password=b", "application/x-www-form-urlencoded");
        Assert.InRange((int)form.StatusCode, 400, 499);
        var longToken = await PostAsync("/api/v1/auth/refresh", new { refreshToken = new string('t', 513) });
        await AssertProblemAsync(longToken, 400, "VALIDATION_FAILED");
        var longGoogle = await PostAsync("/api/v1/auth/google", new { idToken = new string('g', 8193) });
        await AssertProblemAsync(longGoogle, 400, "VALIDATION_FAILED");
    }

    [Fact]
    public async Task Given_ExtremeUnicodeAndWhitespaceCodes_When_TwoFactorVerifyAndOtpEndpoints_Then_Uniform4xx()
    {
        var (email, _) = await VerifiedUserAsync();
        await EnrollTotpAsync(email);
        var challenge = await LoginChallengeAsync(email);

        foreach (var code in new[] { "١٢٣٤٥٦", "12 34 56", "ABCDE-FGHJK", "\t", "123456123456", "%00%00%00" })
        {
            var response = await VerifyTwoFactorAsync(challenge, code);
            Assert.InRange((int)response.StatusCode, 400, 401);
        }

        foreach (var code in new[] { "12345", "1234567", "12345\n", "١٢٣٤٥٦", "      " })
        {
            var response = await PostAsync("/api/v1/auth/verify-email", new { email, code });
            Assert.InRange((int)response.StatusCode, 400, 400);
        }
    }

    // ------------------------------------------------------------------ enumeration

    [Fact]
    public async Task Given_KnownUnknownAndPendingEmails_When_TwoFactorResendAndForgot_Then_ResponsesAreByteIdentical()
    {
        var (known, _) = await VerifiedUserAsync();
        var pending = NewEmail();
        await RegisterAsync(pending);
        var responses = new List<(HttpStatusCode, string)>();
        foreach (var e in new[] { known, pending, NewEmail() })
        {
            var r = await PostAsync("/api/v1/auth/password/forgot", new { email = e });
            responses.Add((r.StatusCode, await r.Content.ReadAsStringAsync()));
            var v = await PostAsync("/api/v1/auth/verify-email", new { email = e, code = "000000" });
            var vBody = JsonSerializer.Deserialize<JsonElement>(await v.Content.ReadAsStringAsync());
            responses.Add((v.StatusCode, vBody.GetProperty("code").GetString() + "|" + vBody.GetProperty("detail").GetString()));
        }

        Assert.Single(responses.Where((_, i) => i % 2 == 0).Distinct());
        Assert.Single(responses.Where((_, i) => i % 2 == 1).Distinct());
    }

    // ------------------------------------------------------------------ secrets in logs

    private sealed class LogSink : ILoggerProvider
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Lines { get; } = new();

        public ILogger CreateLogger(string categoryName) => new Sink(this, categoryName);

        public void Dispose()
        {
        }

        private sealed class Sink(LogSink owner, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
                => owner.Lines.Enqueue($"{category}|{logLevel}|{formatter(state, exception)}|{exception}");
        }
    }

    [Fact]
    public async Task Given_FullSecurityFlows_When_LogsAreCaptured_Then_NoPasswordTokenCodeOrSecretAppears()
    {
        var sink = new LogSink();
        await using var logged = Factory.WithWebHostBuilder(b => b.ConfigureServices(s => s.AddLogging(l =>
        {
            l.ClearProviders();
            l.SetMinimumLevel(LogLevel.Trace);
            l.AddProvider(sink);
        })));
        using var client = logged.CreateClient();
        var secrets = new List<string>();

        async Task<JsonElement> Post(string path, object body, string? bearer = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent(body) };
            if (bearer is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            var response = await client.SendAsync(request);
            var text = await response.Content.ReadAsStringAsync();
            return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
        }

        var email = NewEmail();
        const string wrong = "Wrong-Password-Secret-1234567";
        secrets.AddRange([Password, wrong, Other]);
        await Post("/api/v1/auth/register", new { fullName = "Log Test", email, password = Password });
        var verifyCode = Mail.LastCodeFor(email);
        secrets.Add(verifyCode);
        await Post("/api/v1/auth/verify-email", new { email, code = verifyCode });
        await Post("/api/v1/auth/login", new { email, password = wrong });
        var tokens = await Post("/api/v1/auth/login", new { email, password = Password });
        secrets.Add(Access(tokens));
        secrets.Add(Refresh(tokens));
        var setup = await Post("/api/v1/me/2fa/totp/setup", new { password = Password }, Access(tokens));
        var manualKey = setup.GetProperty("manualKey").GetString()!;
        secrets.Add(manualKey);
        var enable = await Post("/api/v1/me/2fa/totp/enable", new { code = TotpNow(TestBase32.Decode(manualKey)) }, Access(tokens));
        secrets.AddRange(enable.GetProperty("recoveryCodes").EnumerateArray().Select(c => c.GetString()!));
        await Post("/api/v1/auth/refresh", new { refreshToken = Refresh(tokens) });
        await Post("/api/v1/auth/refresh", new { refreshToken = Refresh(tokens) }); // reuse path
        await Post("/api/v1/auth/password/forgot", new { email });
        var resetCode = Mail.LastCodeFor(email);
        secrets.Add(resetCode);
        await Post("/api/v1/auth/password/reset", new { email, code = resetCode, newPassword = Other });
        await Post("/api/v1/auth/google", new { idToken = "never-registered-google-token-value" });
        secrets.Add("never-registered-google-token-value");

        var all = string.Join('\n', sink.Lines);
        Assert.NotEmpty(sink.Lines);
        foreach (var secret in secrets.Where(s => s.Length >= 6).Distinct())
        {
            Assert.DoesNotContain(secret, all, StringComparison.Ordinal);
        }
    }

    private static StringContent JsonContent(object body)
        => new(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

    // ------------------------------------------------------------------ audit rows

    [Fact]
    public async Task Given_FailedLoginsLockoutAndReuse_When_InspectingAudit_Then_RowsMatchOutcomesExactly()
    {
        var (email, userId) = await VerifiedUserAsync();
        for (var i = 0; i < 5; i++)
        {
            await LoginAsync(email, "Wrong-Password-1234567890");
        }

        await LoginAsync(email); // locked
        var audit = await WithDbAsync(db => db.AuditLogs.Where(a => a.UserId == userId).Select(a => new { a.Action, a.Result }).ToListAsync());

        Assert.Equal(6, audit.Count(a => a.Action == "Auth.LoginFailed" && a.Result == "Failure"));
        Assert.Equal(1, audit.Count(a => a.Action == "Auth.LockedOut"));
        Assert.Equal(0, audit.Count(a => a.Action == "Auth.LoginSucceeded"));
    }

    [Fact]
    public async Task Given_WrongTwoFactorGuess_When_Verify_Then_AttemptCounterAuditAndLockoutPersistTogether()
    {
        var (email, userId) = await VerifiedUserAsync();
        var enrolled = await EnrollTotpAsync(email);
        var challenge = await LoginChallengeAsync(email);
        var wrong = WrongCodeFor(TotpNow(enrolled.Secret));

        await VerifyTwoFactorAsync(challenge, wrong);

        Assert.Equal(1, await WithDbAsync(db => db.LoginChallenges.Where(c => c.UserId == userId).Select(c => c.AttemptCount).SingleAsync()));
        Assert.Equal(1, await WithDbAsync(db => db.AuditLogs.CountAsync(a => a.Action == "Auth.TwoFactorFailed" && a.UserId == userId)));
        Assert.Equal(1, await WithDbAsync(db => db.TwoFactorAuths.Where(a => a.UserId == userId).Select(a => a.FailedCount).SingleAsync()));
        Assert.Equal(0, await WithDbAsync(db => db.Authentications.Where(a => a.UserId == userId).Select(a => a.FailedLoginCount).SingleAsync()));
    }
}
