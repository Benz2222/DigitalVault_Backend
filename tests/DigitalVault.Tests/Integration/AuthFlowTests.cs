using System.Net;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.Tests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.Tests.Integration;

/// <summary>Register, verify email, login, /me, refresh, logout through the real pipeline and a real PostgreSQL.</summary>
public sealed class AuthFlowTests : AuthTestBase
{
    [Fact]
    public async Task Given_NewUser_When_RegisterVerifyLoginMeRefreshLogout_Then_WholeFlowWorks()
    {
        var email = NewEmail();

        var registered = await RegisterAsync(email);
        Assert.Equal("PendingVerification", registered.GetProperty("status").GetString());
        Assert.True(registered.GetProperty("userId").GetInt32() > 0);
        Assert.Equal(1, Mail.CountFor(email));

        await VerifyAsync(email);

        var tokens = await LoginOkAsync(email);
        var access = tokens.GetProperty("accessToken").GetString()!;
        var refresh = tokens.GetProperty("refreshToken").GetString()!;
        Assert.Equal(["Owner"], tokens.GetProperty("user").GetProperty("roles").EnumerateArray().Select(r => r.GetString()));
        Assert.True(tokens.GetProperty("accessTokenExpiresAt").GetDateTime() > Time.GetUtcNow().UtcDateTime);

        var me = await GetAsync("/api/v1/me", access);
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        var meBody = await JsonAsync(me);
        Assert.Equal(email.ToLowerInvariant(), meBody.GetProperty("email").GetString());
        Assert.Equal("Test Owner", meBody.GetProperty("fullName").GetString());
        Assert.Equal(registered.GetProperty("userId").GetInt32(), meBody.GetProperty("id").GetInt32());
        Assert.Equal(["Owner"], meBody.GetProperty("roles").EnumerateArray().Select(r => r.GetString()));

        var refreshed = await PostAsync("/api/v1/auth/refresh", new { refreshToken = refresh });
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
        var newTokens = await JsonAsync(refreshed);
        var newRefresh = newTokens.GetProperty("refreshToken").GetString()!;
        Assert.NotEqual(refresh, newRefresh);

        var logout = await PostAsync("/api/v1/auth/logout", new { refreshToken = newRefresh }, newTokens.GetProperty("accessToken").GetString());
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);

        var afterLogout = await PostAsync("/api/v1/auth/refresh", new { refreshToken = newRefresh });
        await AssertProblemAsync(afterLogout, 401, "INVALID_REFRESH_TOKEN");

        var actions = await WithDbAsync(db => db.AuditLogs.Select(a => a.Action).ToListAsync());
        Assert.Contains("Auth.Registered", actions);
        Assert.Contains("Auth.EmailVerified", actions);
        Assert.Contains("Auth.LoginSucceeded", actions);
        Assert.Contains("Auth.LoggedOut", actions);
    }

    [Fact]
    public async Task Given_RoleInBody_When_Register_Then_RoleIgnoredAndUserIsOwner()
    {
        var email = NewEmail();

        var response = await PostAsync("/api/v1/auth/register",
            new { fullName = "Sneaky", email, password = Password, role = "Admin", roles = new[] { "Admin" } });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        await VerifyAsync(email);

        var tokens = await LoginOkAsync(email);
        Assert.Equal(["Owner"], tokens.GetProperty("user").GetProperty("roles").EnumerateArray().Select(r => r.GetString()));
    }

    [Fact]
    public async Task Given_ExistingEmail_When_RegisterAgain_Then_409EvenWithDifferentCaseAndSpaces()
    {
        var email = NewEmail();
        await RegisterAsync(email);

        var again = await PostAsync("/api/v1/auth/register",
            new { fullName = "Other", email = "  " + email.ToUpperInvariant() + " ", password = Password });

        await AssertProblemAsync(again, 409, "EMAIL_ALREADY_EXISTS");
        Assert.Equal(1, await WithDbAsync(db => db.Users.CountAsync(u => u.Email == email.ToLower())));
    }

    [Fact]
    public async Task Given_ParallelRegistrationsOfSameEmail_When_Register_Then_OneCreatedOthers409()
    {
        var email = NewEmail();

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ =>
            PostAsync("/api/v1/auth/register", new { fullName = "Racer", email, password = Password })));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(5, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        foreach (var conflict in responses.Where(r => r.StatusCode == HttpStatusCode.Conflict))
        {
            await AssertProblemAsync(conflict, 409, "EMAIL_ALREADY_EXISTS");
        }
    }

    [Fact]
    public async Task Given_MixedCaseEmail_When_RegisterAndLogin_Then_StoredLowerCaseTrimmed()
    {
        var email = NewEmail();
        await PostAsync("/api/v1/auth/register", new { fullName = "  Spaced Name  ", email = $" {email} ", password = Password });
        await VerifyAsync(email);

        var login = await PostAsync("/api/v1/auth/login", new { email = email.ToUpperInvariant(), password = Password });

        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var user = await WithDbAsync(db => db.Users.SingleAsync(u => u.Email == email.ToLower()));
        Assert.Equal("Spaced Name", user.FullName);
    }

    [Fact]
    public async Task Given_UnverifiedUser_When_LoginWithRightPassword_Then_EmailNotVerified_AndWrongPasswordStaysGeneric()
    {
        var email = NewEmail();
        await RegisterAsync(email);

        await AssertProblemAsync(await LoginAsync(email), 401, "EMAIL_NOT_VERIFIED");
        await AssertProblemAsync(await LoginAsync(email, "Wrong-Password-1234567890"), 401, "INVALID_CREDENTIALS");
    }

    [Fact]
    public async Task Given_MailSenderFails_When_Register_Then_StillCreatedAndResendDeliversLater()
    {
        var email = NewEmail();
        Mail.FailSending = true;

        var registered = await PostAsync("/api/v1/auth/register", new { fullName = "No Mail", email, password = Password });

        Assert.Equal(HttpStatusCode.Created, registered.StatusCode);
        Assert.Equal(0, Mail.CountFor(email));
        Assert.Equal(1, await WithDbAsync(db => db.Users.CountAsync(u => u.Email == email.ToLower())));

        Mail.FailSending = false;
        Time.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync("/api/v1/auth/resend-verification", new { email })).StatusCode);
        await VerifyAsync(email);
    }

    // ---------------- password policy ----------------

    [Theory]
    [InlineData(11, false)]
    [InlineData(12, true)]
    [InlineData(128, true)]
    [InlineData(129, false)]
    public async Task Given_PasswordLength_When_Register_Then_BoundaryEnforced(int length, bool accepted)
    {
        var password = "a1" + new string('x', length - 2);
        Assert.Equal(length, password.Length);

        var response = await PostAsync("/api/v1/auth/register", new { fullName = "Len", email = NewEmail(), password });

        if (accepted)
        {
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        }
        else
        {
            await AssertProblemAsync(response, 400, "VALIDATION_FAILED");
            Assert.True((await JsonAsync(response)).GetProperty("errors").TryGetProperty("password", out _));
        }
    }

    [Theory]
    [InlineData("onlyletterslongenoughforpolicy")]
    [InlineData("123456789012345678901234567")]
    public async Task Given_PasswordWithoutLetterOrDigit_When_Register_Then_400(string password)
    {
        var response = await PostAsync("/api/v1/auth/register", new { fullName = "Weak", email = NewEmail(), password });

        await AssertProblemAsync(response, 400, "VALIDATION_FAILED");
    }

    [Fact]
    public async Task Given_ShortWrongPassword_When_Login_Then_401InvalidCredentialsNot400()
    {
        var email = NewEmail();
        await RegisterVerifiedAsync(email);

        await AssertProblemAsync(await LoginAsync(email, "short1"), 401, "INVALID_CREDENTIALS");
    }

    [Fact]
    public async Task Given_InvalidInputs_When_CallingAuthEndpoints_Then_400WithFieldErrors()
    {
        var register = await PostAsync("/api/v1/auth/register", new { fullName = "", email = "not-an-email", password = Password });
        await AssertProblemAsync(register, 400, "VALIDATION_FAILED");
        var errors = (await JsonAsync(register)).GetProperty("errors");
        Assert.True(errors.TryGetProperty("fullName", out _));
        Assert.True(errors.TryGetProperty("email", out _));

        await AssertProblemAsync(await PostAsync("/api/v1/auth/login", new { email = "", password = "" }), 400, "VALIDATION_FAILED");
        await AssertProblemAsync(await PostAsync("/api/v1/auth/verify-email", new { email = "a@b.test", code = "12" }), 400, "VALIDATION_FAILED");
        await AssertProblemAsync(await PostAsync("/api/v1/auth/refresh", new { refreshToken = "" }), 400, "VALIDATION_FAILED");

        var noBody = await Client.PostAsync("/api/v1/auth/login", new StringContent("", System.Text.Encoding.UTF8, "application/json"));
        await AssertProblemAsync(noBody, 400, "VALIDATION_FAILED");
    }

    // ---------------- OTP ----------------

    [Fact]
    public async Task Given_WrongCodes_When_VerifyEmailFiveTimes_Then_EvenTheRightCodeIsRejected()
    {
        var email = NewEmail();
        await RegisterAsync(email);
        var right = Mail.LastCodeFor(email);
        var wrong = right == "000000" ? "111111" : "000000";

        for (var i = 0; i < 5; i++)
        {
            await AssertProblemAsync(await PostAsync("/api/v1/auth/verify-email", new { email, code = wrong }), 400, "INVALID_OTP");
        }

        await AssertProblemAsync(await PostAsync("/api/v1/auth/verify-email", new { email, code = right }), 400, "INVALID_OTP");
        Assert.Equal(5, await WithDbAsync(db => db.OtpChallenges.Select(c => c.AttemptCount).SingleAsync()));
        await AssertProblemAsync(await LoginAsync(email), 401, "EMAIL_NOT_VERIFIED");
    }

    [Fact]
    public async Task Given_ExpiredCode_When_Verify_Then_InvalidOtp_AndNewCodeAfterResendWorks()
    {
        var email = NewEmail();
        await RegisterAsync(email);
        var old = Mail.LastCodeFor(email);

        Time.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));
        await AssertProblemAsync(await PostAsync("/api/v1/auth/verify-email", new { email, code = old }), 400, "INVALID_OTP");

        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync("/api/v1/auth/resend-verification", new { email })).StatusCode);
        Assert.Equal(2, Mail.CountFor(email));
        await VerifyAsync(email);
    }

    [Fact]
    public async Task Given_RecentCode_When_ResendWithinCooldown_Then_204ButNoNewMail_AndNewCodeInvalidatesOld()
    {
        var email = NewEmail();
        await RegisterAsync(email);
        var first = Mail.LastCodeFor(email);

        Time.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync("/api/v1/auth/resend-verification", new { email })).StatusCode);
        Assert.Equal(1, Mail.CountFor(email));

        Time.Advance(TimeSpan.FromSeconds(31));
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync("/api/v1/auth/resend-verification", new { email })).StatusCode);
        Assert.Equal(2, Mail.CountFor(email));
        var second = Mail.LastCodeFor(email);

        if (first != second)
        {
            await AssertProblemAsync(await PostAsync("/api/v1/auth/verify-email", new { email, code = first }), 400, "INVALID_OTP");
        }

        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync("/api/v1/auth/verify-email", new { email, code = second })).StatusCode);
        Assert.Equal(2, await WithDbAsync(db => db.OtpChallenges.CountAsync(c => c.Purpose == OtpPurpose.EmailVerification)));
        Assert.Equal(0, await WithDbAsync(db => db.OtpChallenges.CountAsync(c => c.ConsumedAt == null)));
    }

    [Fact]
    public async Task Given_UnknownOrVerifiedEmail_When_ResendOrVerify_Then_ResendIs204AndVerifyIsGenericInvalidOtp()
    {
        Assert.Equal(HttpStatusCode.NoContent,
            (await PostAsync("/api/v1/auth/resend-verification", new { email = NewEmail() })).StatusCode);

        var unknown = await PostAsync("/api/v1/auth/verify-email", new { email = NewEmail(), code = "123456" });
        await AssertProblemAsync(unknown, 400, "INVALID_OTP");

        var email = NewEmail();
        await RegisterVerifiedAsync(email);
        var before = Mail.CountFor(email);
        Time.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync("/api/v1/auth/resend-verification", new { email })).StatusCode);
        Assert.Equal(before, Mail.CountFor(email));
    }

    [Fact]
    public async Task Given_LockedUser_When_VerifyEmailWithValidCode_Then_StatusIsNotReactivated()
    {
        var email = NewEmail();
        await RegisterAsync(email);
        await WithDbAsync(async db =>
        {
            var user = await db.Users.SingleAsync(u => u.Email == email.ToLower());
            user.Status = UserStatus.Locked;
            await db.SaveChangesAsync();
        });

        await VerifyAsync(email);

        Assert.Equal(UserStatus.Locked, await WithDbAsync(db => db.Users.Where(u => u.Email == email.ToLower()).Select(u => u.Status).SingleAsync()));
        await AssertProblemAsync(await LoginAsync(email), 401, "ACCOUNT_DISABLED");
    }

    // ---------------- lockout ----------------

    [Fact]
    public async Task Given_FiveWrongPasswords_When_LoginWithRightPassword_Then_LockedUntilClockMovesOn()
    {
        var email = NewEmail();
        await RegisterVerifiedAsync(email);

        for (var i = 0; i < 5; i++)
        {
            await AssertProblemAsync(await LoginAsync(email, "Wrong-Password-1234567890"), 401, "INVALID_CREDENTIALS");
        }

        await AssertProblemAsync(await LoginAsync(email), 401, "ACCOUNT_LOCKED_OUT");
        Time.Advance(TimeSpan.FromMinutes(14));
        await AssertProblemAsync(await LoginAsync(email), 401, "ACCOUNT_LOCKED_OUT");

        Time.Advance(TimeSpan.FromMinutes(1) + TimeSpan.FromSeconds(1));
        await LoginOkAsync(email);

        var auth = await WithDbAsync(db => db.Authentications.SingleAsync(a => a.User.Email == email.ToLower()));
        Assert.Equal(0, auth.FailedLoginCount);
        Assert.Null(auth.LockedUntil);
        Assert.NotNull(auth.LastLoginAt);
        var actions = await WithDbAsync(db => db.AuditLogs.Select(a => a.Action).ToListAsync());
        Assert.Contains("Auth.LockedOut", actions);
        Assert.Contains("Auth.LoginFailed", actions);
    }

    [Fact]
    public async Task Given_ConcurrentWrongPasswords_When_Login_Then_NoIncrementIsLost()
    {
        var email = NewEmail();
        await RegisterVerifiedAsync(email);

        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => LoginAsync(email, "Wrong-Password-1234567890")));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode));
        var auth = await WithDbAsync(db => db.Authentications.SingleAsync(a => a.User.Email == email.ToLower()));
        Assert.Equal(5, auth.FailedLoginCount);
        Assert.NotNull(auth.LockedUntil);
    }

    [Fact]
    public async Task Given_UnknownEmailAndWrongPassword_When_Login_Then_IdenticalResponses()
    {
        var email = NewEmail();
        await RegisterVerifiedAsync(email);

        var wrongPassword = await LoginAsync(email, "Wrong-Password-1234567890");
        var unknownEmail = await LoginAsync(NewEmail(), "Wrong-Password-1234567890");

        Assert.Equal(wrongPassword.StatusCode, unknownEmail.StatusCode);
        var a = await JsonAsync(wrongPassword);
        var b = await JsonAsync(unknownEmail);
        foreach (var field in new[] { "code", "title", "detail", "status" })
        {
            Assert.Equal(a.GetProperty(field).ToString(), b.GetProperty(field).ToString());
        }
    }

    [Fact]
    public async Task Given_DisabledUser_When_LoginWithRightPassword_Then_AccountDisabledButWrongPasswordGeneric()
    {
        var email = NewEmail();
        await RegisterVerifiedAsync(email);
        await WithDbAsync(async db =>
        {
            var user = await db.Users.SingleAsync(u => u.Email == email.ToLower());
            user.Status = UserStatus.Disabled;
            await db.SaveChangesAsync();
        });

        await AssertProblemAsync(await LoginAsync(email), 401, "ACCOUNT_DISABLED");
        await AssertProblemAsync(await LoginAsync(email, "Wrong-Password-1234567890"), 401, "INVALID_CREDENTIALS");
    }

    [Fact]
    public async Task Given_TwoFactorEnabled_When_Login_Then_ChallengeWithoutTokens()
    {
        var email = NewEmail();
        var registered = await RegisterVerifiedAsync(email);
        var userId = registered.GetProperty("userId").GetInt32();
        await WithDbAsync(async db =>
        {
            db.TwoFactorAuths.Add(new TwoFactorAuth { UserId = userId, Method = TwoFactorMethod.Email, IsEnabled = true });
            await db.SaveChangesAsync();
        });

        var response = await LoginAsync(email);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("accessToken", body);
        Assert.DoesNotContain("refreshToken", body);
        Assert.Contains("challengeId", body);
        Assert.Equal(0, await WithDbAsync(db => db.RefreshTokens.CountAsync()));
    }

    // ---------------- logout ----------------

    [Fact]
    public async Task Given_NoToken_When_LogoutOrMe_Then_401ProblemJson()
    {
        await AssertProblemAsync(await PostAsync("/api/v1/auth/logout", new { refreshToken = "x" }), 401, "UNAUTHENTICATED");
        await AssertProblemAsync(await GetAsync("/api/v1/me"), 401, "UNAUTHENTICATED");
        await AssertProblemAsync(await GetAsync("/api/v1/me", "not-a-jwt"), 401, "UNAUTHENTICATED");
    }

    [Fact]
    public async Task Given_OtherUsersRefreshToken_When_Logout_Then_204ButTokenStaysValid()
    {
        var alice = NewEmail();
        var bob = NewEmail();
        await RegisterVerifiedAsync(alice);
        await RegisterVerifiedAsync(bob);
        var aliceTokens = await LoginOkAsync(alice);
        var bobTokens = await LoginOkAsync(bob);

        var response = await PostAsync("/api/v1/auth/logout",
            new { refreshToken = aliceTokens.GetProperty("refreshToken").GetString() },
            bobTokens.GetProperty("accessToken").GetString());

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var stillWorks = await PostAsync("/api/v1/auth/refresh", new { refreshToken = aliceTokens.GetProperty("refreshToken").GetString() });
        Assert.Equal(HttpStatusCode.OK, stillWorks.StatusCode);
    }

    [Fact]
    public async Task Given_UnknownRefreshToken_When_LogoutOrRefresh_Then_LogoutIs204AndRefreshIs401()
    {
        var email = NewEmail();
        await RegisterVerifiedAsync(email);
        var tokens = await LoginOkAsync(email);

        var logout = await PostAsync("/api/v1/auth/logout", new { refreshToken = "does-not-exist" },
            tokens.GetProperty("accessToken").GetString());
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);

        await AssertProblemAsync(await PostAsync("/api/v1/auth/refresh", new { refreshToken = "does-not-exist" }), 401, "INVALID_REFRESH_TOKEN");
    }
}
