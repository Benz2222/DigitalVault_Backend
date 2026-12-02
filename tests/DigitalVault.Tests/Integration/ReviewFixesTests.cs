using System.Net;
using System.Text.Json;
using DigitalVault.BLL.Interfaces;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.Tests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.Tests.Integration;

/// <summary>One simple test per review fix on the login feature.</summary>
public sealed class ReviewFixesTests : AuthTestBase
{
    private async Task<(string Email, int UserId)> VerifiedUserAsync()
    {
        var email = NewEmail();
        var registered = await RegisterVerifiedAsync(email);
        return (email, registered.GetProperty("userId").GetInt32());
    }

    private static string Wrong(string right) => right == "000000" ? "111111" : "000000";

    // ---------------------------------------------------------------- 1. second-factor lockout

    [Fact]
    public async Task Given_FourWrongCodes_When_PasswordLoginThenOneMoreWrong_Then_FactorLocksBecausePasswordLoginDoesNotReset()
    {
        var (email, userId) = await VerifiedUserAsync();
        var enrolled = await EnrollTotpAsync(email);
        var wrong = Wrong(TotpNow(enrolled.Secret));
        var first = await LoginChallengeAsync(email);
        for (var i = 0; i < 4; i++)
        {
            await AssertProblemAsync(await VerifyTwoFactorAsync(first, wrong), 401, "INVALID_TWO_FACTOR_CODE");
        }

        var second = await LoginChallengeAsync(email); // a correct password login in between must not clear the counter
        Assert.Equal(4, await WithDbAsync(db => db.TwoFactorAuths.Where(t => t.UserId == userId).Select(t => t.FailedCount).SingleAsync()));
        await AssertProblemAsync(await VerifyTwoFactorAsync(second, wrong), 401, "INVALID_TWO_FACTOR_CODE");

        var third = await LoginChallengeAsync(email);
        await AssertProblemAsync(await VerifyTwoFactorAsync(third, TotpNow(enrolled.Secret)), 401, "ACCOUNT_LOCKED_OUT");
    }

    [Fact]
    public async Task Given_CorrectCode_When_Verify_Then_CounterIsReset()
    {
        var (email, userId) = await VerifiedUserAsync();
        var enrolled = await EnrollTotpAsync(email);
        var challenge = await LoginChallengeAsync(email);
        await VerifyTwoFactorAsync(challenge, Wrong(TotpNow(enrolled.Secret)));

        var ok = await VerifyTwoFactorAsync(challenge, TotpNow(enrolled.Secret));

        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(0, await WithDbAsync(db => db.TwoFactorAuths.Where(t => t.UserId == userId).Select(t => t.FailedCount).SingleAsync()));
    }

    [Fact]
    public async Task Given_WrongCodesOnDisable_When_FiveReached_Then_403LockedEvenWithTheRightCode()
    {
        var (email, _) = await VerifiedUserAsync();
        var enrolled = await EnrollTotpAsync(email);
        var access = Access(enrolled.Tokens);
        var wrong = Wrong(TotpNow(enrolled.Secret));

        for (var i = 0; i < 5; i++)
        {
            await AssertProblemAsync(await PostAsync("/api/v1/me/2fa/disable", new { password = Password, code = wrong }, access), 400, "INVALID_TWO_FACTOR_CODE");
        }

        await AssertProblemAsync(await PostAsync("/api/v1/me/2fa/disable", new { password = Password, code = TotpNow(enrolled.Secret) }, access), 403, "ACCOUNT_LOCKED_OUT");
        Time.Advance(TimeSpan.FromMinutes(16)); // the lock expires by itself (the access token has expired too: refresh first)
        var fresh = await JsonAsync(await PostAsync("/api/v1/auth/refresh", new { refreshToken = Refresh(enrolled.Tokens) }));
        Assert.Equal(HttpStatusCode.OK, (await PostAsync("/api/v1/me/2fa/disable", new { password = Password, code = TotpNow(enrolled.Secret) }, Access(fresh))).StatusCode);
    }

    [Fact]
    public async Task Given_GoogleOnlyAccountWithTotp_When_FiveWrongCodes_Then_FactorLocks()
    {
        var email = NewEmail();
        Google.Register("g", new GoogleIdentity("sub-lock", email, true, "Google Only"));
        var tokens = await JsonAsync(await PostAsync("/api/v1/auth/google", new { idToken = "g" }));
        var setup = await JsonAsync(await PostAsync("/api/v1/me/2fa/totp/setup", new { }, Access(tokens)));
        var secret = TestBase32.Decode(setup.GetProperty("manualKey").GetString()!);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync("/api/v1/me/2fa/totp/enable", new { code = TotpNow(secret) }, Access(tokens))).StatusCode);
        Time.Advance(TimeSpan.FromSeconds(30));
        var wrong = Wrong(TotpNow(secret));

        for (var i = 0; i < 5; i++)
        {
            var challenge = await JsonAsync(await PostAsync("/api/v1/auth/google", new { idToken = "g" }));
            await AssertProblemAsync(await VerifyTwoFactorAsync(challenge, wrong), 401, "INVALID_TWO_FACTOR_CODE");
        }

        var last = await JsonAsync(await PostAsync("/api/v1/auth/google", new { idToken = "g" }));
        await AssertProblemAsync(await VerifyTwoFactorAsync(last, TotpNow(secret)), 401, "ACCOUNT_LOCKED_OUT");
    }

    [Fact]
    public async Task Given_EmailCodeStillInCooldown_When_NewLoginChallenge_Then_NoNewMailAndOldCodeWorks()
    {
        var (email, _) = await VerifiedUserAsync();
        var tokens = await LoginOkAsync(email);
        await PostAsync("/api/v1/me/2fa/email/setup", new { }, Access(tokens));
        Assert.Equal(HttpStatusCode.OK, (await PostAsync("/api/v1/me/2fa/email/enable", new { code = Mail.LastCodeFor(email) }, Access(tokens))).StatusCode);
        Time.Advance(TimeSpan.FromSeconds(61));

        await LoginChallengeAsync(email);
        var mailsAfterFirst = Mail.CountFor(email);
        var code = Mail.LastCodeFor(email);
        var second = await LoginChallengeAsync(email); // inside the 60 s cooldown

        Assert.Equal(mailsAfterFirst, Mail.CountFor(email));
        Assert.Equal(HttpStatusCode.OK, (await VerifyTwoFactorAsync(second, code)).StatusCode);
    }

    // ---------------------------------------------------------------- 2. refresh token stamp

    [Fact]
    public async Task Given_StampChangedOrMissingOnToken_When_Refresh_Then_401()
    {
        var (email, userId) = await VerifiedUserAsync();
        var changed = await LoginOkAsync(email);
        await WithDbAsync(async db =>
        {
            var token = await db.RefreshTokens.SingleAsync(t => t.UserId == userId);
            token.SecurityStamp = Guid.NewGuid();
            await db.SaveChangesAsync();
        });
        await AssertProblemAsync(await PostAsync("/api/v1/auth/refresh", new { refreshToken = Refresh(changed) }), 401, "INVALID_REFRESH_TOKEN");

        var legacy = await LoginOkAsync(email);
        await WithDbAsync(async db =>
        {
            foreach (var token in await db.RefreshTokens.Where(t => t.UserId == userId && t.RevokedAt == null).ToListAsync())
            {
                token.SecurityStamp = null; // a row from before the column existed
            }

            await db.SaveChangesAsync();
        });
        await AssertProblemAsync(await PostAsync("/api/v1/auth/refresh", new { refreshToken = Refresh(legacy) }), 401, "INVALID_REFRESH_TOKEN");
    }

    // ---------------------------------------------------------------- 3. one enabled method

    [Fact]
    public async Task Given_PendingTotp_When_EnablingEmailInstead_Then_SwitchWorksAndOnlyOneRowRemains()
    {
        var (email, userId) = await VerifiedUserAsync();
        var tokens = await LoginOkAsync(email);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync("/api/v1/me/2fa/totp/setup", new { password = Password }, Access(tokens))).StatusCode);
        await PostAsync("/api/v1/me/2fa/email/setup", new { }, Access(tokens));

        var enable = await PostAsync("/api/v1/me/2fa/email/enable", new { code = Mail.LastCodeFor(email) }, Access(tokens));

        Assert.Equal(HttpStatusCode.OK, enable.StatusCode);
        var rows = await WithDbAsync(db => db.TwoFactorAuths.Where(t => t.UserId == userId).ToListAsync());
        Assert.Equal(TwoFactorMethod.Email, Assert.Single(rows).Method);
    }

    // ---------------------------------------------------------------- 5. immediate logout and revocation

    [Fact]
    public async Task Given_Logout_When_UsingTheAccessToken_Then_401AtOnce()
    {
        var (email, _) = await VerifiedUserAsync();
        var tokens = await LoginOkAsync(email);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/api/v1/me", Access(tokens))).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync("/api/v1/auth/logout", new { refreshToken = Refresh(tokens) }, Access(tokens))).StatusCode);

        await AssertProblemAsync(await GetAsync("/api/v1/me", Access(tokens)), 401, "UNAUTHENTICATED");
    }

    [Fact]
    public async Task Given_RefreshRotation_When_UsingOldAndNewAccessTokens_Then_BothStillWork()
    {
        var (email, _) = await VerifiedUserAsync();
        var tokens = await LoginOkAsync(email);

        var rotated = await JsonAsync(await PostAsync("/api/v1/auth/refresh", new { refreshToken = Refresh(tokens) }));

        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/api/v1/me", Access(rotated))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/api/v1/me", Access(tokens))).StatusCode);
    }

    [Fact]
    public async Task Given_SessionRevokedFromAnotherSession_When_ItsAccessTokenIsUsed_Then_401AtOnce()
    {
        var (email, _) = await VerifiedUserAsync();
        var victim = await LoginOkAsync(email);
        var admin = await LoginOkAsync(email);
        var sessions = await JsonAsync(await GetAsync("/api/v1/me/sessions", Access(admin)));
        var other = sessions.EnumerateArray().Single(s => !s.GetProperty("isCurrent").GetBoolean()).GetProperty("id").GetString();

        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAsync($"/api/v1/me/sessions/{other}", Access(admin))).StatusCode);

        await AssertProblemAsync(await GetAsync("/api/v1/me", Access(victim)), 401, "UNAUTHENTICATED");
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/api/v1/me", Access(admin))).StatusCode);
    }

    // ---------------------------------------------------------------- 6. PUT /me/password is not an oracle

    [Fact]
    public async Task Given_SameNewPassword_When_CurrentWrongOrLockedOrRight_Then_OnlyTheRightOneRevealsUnchanged()
    {
        var (email, _) = await VerifiedUserAsync();
        var tokens = await LoginOkAsync(email);
        const string guess = "Guessed-Password-12345678";

        // wrong current password == new password: still the ordinary wrong-password answer
        await AssertProblemAsync(await PutAsync("/api/v1/me/password", new { currentPassword = guess, newPassword = guess }, Access(tokens)), 400, "INVALID_PASSWORD");

        // the right current password with the same new one is the only case that says "unchanged"
        await AssertProblemAsync(await PutAsync("/api/v1/me/password", new { currentPassword = Password, newPassword = Password }, Access(tokens)), 400, "PASSWORD_UNCHANGED");

        // locked: the lockout answer comes first, even with the right password and an unchanged one
        for (var i = 0; i < 4; i++)
        {
            await PutAsync("/api/v1/me/password", new { currentPassword = guess, newPassword = guess }, Access(tokens));
        }

        await AssertProblemAsync(await PutAsync("/api/v1/me/password", new { currentPassword = Password, newPassword = Password }, Access(tokens)), 403, "ACCOUNT_LOCKED_OUT");
    }

    // ---------------------------------------------------------------- 7. a successful OTP consumes every live code

    [Fact]
    public async Task Given_TwoLiveCodesOfOnePurpose_When_OneIsUsed_Then_BothAreConsumed()
    {
        var email = NewEmail();
        var registered = await RegisterAsync(email);
        var userId = registered.GetProperty("userId").GetInt32();
        await WithDbAsync(async db =>
        {
            var live = await db.OtpChallenges.SingleAsync(c => c.UserId == userId);
            db.OtpChallenges.Add(new OtpChallenge
            {
                UserId = userId,
                Purpose = live.Purpose,
                CodeHash = live.CodeHash, // a second live row that accepts the same code
                ExpiresAt = live.ExpiresAt,
                CreatedAt = live.CreatedAt,
            });
            await db.SaveChangesAsync();
        });

        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync("/api/v1/auth/verify-email", new { email, code = Mail.LastCodeFor(email) })).StatusCode);

        Assert.Equal(0, await WithDbAsync(db => db.OtpChallenges.CountAsync(c => c.UserId == userId && c.ConsumedAt == null)));
    }

    // ---------------------------------------------------------------- 8. NUL characters and surrogate pairs

    [Theory]
    [InlineData("/api/v1/auth/register")]
    [InlineData("/api/v1/auth/login")]
    [InlineData("/api/v1/auth/password/forgot")]
    [InlineData("/api/v1/auth/verify-email")]
    [InlineData("/api/v1/auth/password/reset")]
    [InlineData("/api/v1/auth/refresh")]
    public async Task Given_NulCharacterInInput_When_PostingAuthBody_Then_400NotServerError(string path)
    {
        var nul = "a\u0000b";
        object body = path switch
        {
            "/api/v1/auth/register" => new { fullName = nul, email = NewEmail(), password = Password },
            "/api/v1/auth/login" => new { email = nul + "@example.test", password = Password },
            "/api/v1/auth/password/forgot" => new { email = nul + "@example.test" },
            "/api/v1/auth/verify-email" => new { email = NewEmail(), code = "12\u00003456" },
            "/api/v1/auth/password/reset" => new { email = NewEmail(), code = "123456", newPassword = Password + nul },
            _ => new { refreshToken = nul },
        };

        var response = await PostAsync(path, body);

        Assert.True((int)response.StatusCode is 400 or 401, $"{path} returned {(int)response.StatusCode}");
        Assert.NotEqual(HttpStatusCode.InternalServerError, response.StatusCode);
        if (path != "/api/v1/auth/refresh")
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
    }

    [Fact]
    public async Task Given_NulCharacterInProfile_When_PutMe_Then_400()
    {
        var (email, _) = await VerifiedUserAsync();
        var tokens = await LoginOkAsync(email);

        await AssertProblemAsync(await PutAsync("/api/v1/me", new { fullName = "Name", phone = "09\u000012345" }, Access(tokens)), 400, "VALIDATION_FAILED");
    }

    [Fact]
    public async Task Given_GoogleNameCutInsideASurrogatePair_When_FirstLogin_Then_StoredNameIsWellFormed()
    {
        var email = NewEmail();
        Google.Register("g", new GoogleIdentity("sub-emoji", email, true, new string('a', 99) + "\U0001F600\U0001F600"));

        Assert.Equal(HttpStatusCode.OK, (await PostAsync("/api/v1/auth/google", new { idToken = "g" })).StatusCode);

        var name = await WithDbAsync(db => db.Users.Where(u => u.Email == email.ToLowerInvariant()).Select(u => u.FullName).SingleAsync());
        Assert.False(char.IsHighSurrogate(name[^1]));
        Assert.True(name.Length <= 100);
    }
}
