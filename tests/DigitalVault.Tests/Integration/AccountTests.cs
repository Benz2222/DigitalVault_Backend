using System.Net;
using System.Text.Json;
using DigitalVault.BLL.Interfaces;
using DigitalVault.DAL.Enums;
using DigitalVault.Tests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.JsonWebTokens;

namespace DigitalVault.Tests.Integration;

/// <summary>Profile, change/set password and the session list of the signed-in caller.</summary>
public sealed class AccountTests : AuthTestBase
{
    private const string OtherPassword = "Another-Strong-Password-42";

    private async Task<(string Email, int UserId, JsonElement Tokens)> SignedInAsync()
    {
        var email = NewEmail();
        var registered = await RegisterVerifiedAsync(email);
        return (email, registered.GetProperty("userId").GetInt32(), await LoginOkAsync(email));
    }

    // ---------------- profile ----------------

    [Fact]
    public async Task Given_SignedInUser_When_UpdateProfile_Then_NameAndPhoneChange_EmailAndRolesNeverDo()
    {
        var (email, userId, tokens) = await SignedInAsync();

        var response = await PutAsync("/api/v1/me",
            new { fullName = "  New Name  ", phone = "+84 912 345 678", email = "evil@example.test", roles = new[] { "Admin" }, userId = 999 },
            Access(tokens));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonAsync(response);
        Assert.Equal("New Name", body.GetProperty("fullName").GetString());
        Assert.Equal("+84 912 345 678", body.GetProperty("phone").GetString());
        Assert.Equal(email.ToLowerInvariant(), body.GetProperty("email").GetString());
        Assert.Equal(["Owner"], body.GetProperty("roles").EnumerateArray().Select(r => r.GetString()));
        Assert.True(body.GetProperty("hasPassword").GetBoolean());
        Assert.False(body.GetProperty("twoFactorEnabled").GetBoolean());
        Assert.Equal(userId, body.GetProperty("id").GetInt32());
        Assert.Contains("User.ProfileUpdated", await WithDbAsync(db => db.AuditLogs.Select(a => a.Action).ToListAsync()));

        var cleared = await PutAsync("/api/v1/me", new { fullName = "Name", phone = (string?)null }, Access(tokens));
        Assert.Equal(JsonValueKind.Null, (await JsonAsync(cleared)).GetProperty("phone").ValueKind);
    }

    [Theory]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData("Valid Name", "abc")]
    [InlineData("Valid Name", "123456789012345678901")]
    public async Task Given_InvalidProfile_When_Update_Then_400(string fullName, string? phone)
    {
        var (_, _, tokens) = await SignedInAsync();

        await AssertProblemAsync(await PutAsync("/api/v1/me", new { fullName, phone }, Access(tokens)), 400, "VALIDATION_FAILED");
    }

    [Fact]
    public async Task Given_NoToken_When_CallingMeEndpoints_Then_401()
    {
        await AssertProblemAsync(await PutAsync("/api/v1/me", new { fullName = "x" }, null), 401, "UNAUTHENTICATED");
        await AssertProblemAsync(await PutAsync("/api/v1/me/password", new { currentPassword = "a", newPassword = "b" }, null), 401, "UNAUTHENTICATED");
        await AssertProblemAsync(await GetAsync("/api/v1/me/sessions"), 401, "UNAUTHENTICATED");
        await AssertProblemAsync(await DeleteAsync($"/api/v1/me/sessions/{Guid.NewGuid()}", null), 401, "UNAUTHENTICATED");
        await AssertProblemAsync(await PostAsync("/api/v1/me/password/request-code", new { }), 401, "UNAUTHENTICATED");
    }

    // ---------------- change password ----------------

    [Fact]
    public async Task Given_CurrentPassword_When_Change_Then_AllSessionsReplacedByOneFreshSession()
    {
        var (email, _, tokens) = await SignedInAsync();
        var other = await LoginOkAsync(email); // a second device

        var response = await PutAsync("/api/v1/me/password", new { currentPassword = Password, newPassword = OtherPassword }, Access(tokens));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var fresh = await JsonAsync(response);
        await AssertProblemAsync(await GetAsync("/api/v1/me", Access(tokens)), 401, "UNAUTHENTICATED");
        await AssertProblemAsync(await GetAsync("/api/v1/me", Access(other)), 401, "UNAUTHENTICATED");
        await AssertProblemAsync(await PostAsync("/api/v1/auth/refresh", new { refreshToken = Refresh(tokens) }), 401, "INVALID_REFRESH_TOKEN");
        await AssertProblemAsync(await PostAsync("/api/v1/auth/refresh", new { refreshToken = Refresh(other) }), 401, "INVALID_REFRESH_TOKEN");
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/api/v1/me", Access(fresh))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync("/api/v1/auth/refresh", new { refreshToken = Refresh(fresh) })).StatusCode);
        await AssertProblemAsync(await LoginAsync(email, Password), 401, "INVALID_CREDENTIALS");
        await LoginOkAsync(email, OtherPassword);
        Assert.Contains("Auth.PasswordChanged", await WithDbAsync(db => db.AuditLogs.Select(a => a.Action).ToListAsync()));
        Assert.Contains(Mail.Sent, m => m.ToAddress == email.ToLowerInvariant() && m.Subject.Contains("password was changed"));
        Assert.All(Mail.Sent.Select(m => m.TextBody), body => Assert.DoesNotContain(OtherPassword, body));
    }

    [Fact]
    public async Task Given_WrongCurrentPassword_When_ChangeRepeatedly_Then_400ThenLockoutAndNothingChanges()
    {
        var (email, _, tokens) = await SignedInAsync();

        for (var i = 0; i < 5; i++)
        {
            await AssertProblemAsync(
                await PutAsync("/api/v1/me/password", new { currentPassword = "Wrong-Password-1234567890", newPassword = OtherPassword }, Access(tokens)),
                400, "INVALID_PASSWORD");
        }

        // locked now: even the right password is refused for this operation and for signing in
        await AssertProblemAsync(
            await PutAsync("/api/v1/me/password", new { currentPassword = Password, newPassword = OtherPassword }, Access(tokens)), 403, "ACCOUNT_LOCKED_OUT");
        await AssertProblemAsync(await LoginAsync(email), 401, "ACCOUNT_LOCKED_OUT");
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/api/v1/me", Access(tokens))).StatusCode); // the session itself was not touched
        Assert.Contains("Auth.ReauthenticationFailed", await WithDbAsync(db => db.AuditLogs.Select(a => a.Action).ToListAsync()));
    }

    [Fact]
    public async Task Given_SameOrWeakNewPassword_When_Change_Then_400()
    {
        var (_, _, tokens) = await SignedInAsync();

        var same = await PutAsync("/api/v1/me/password", new { currentPassword = Password, newPassword = Password }, Access(tokens));
        await AssertProblemAsync(same, 400, "PASSWORD_UNCHANGED");
        await AssertProblemAsync(
            await PutAsync("/api/v1/me/password", new { currentPassword = Password, newPassword = "short1" }, Access(tokens)), 400, "VALIDATION_FAILED");
        await AssertProblemAsync(
            await PutAsync("/api/v1/me/password", new { currentPassword = "", newPassword = OtherPassword }, Access(tokens)), 400, "VALIDATION_FAILED");
    }

    // ---------------- set password (Google-only account) ----------------

    private async Task<(string Email, JsonElement Tokens)> GoogleOnlyAsync(string subject)
    {
        var email = NewEmail();
        Google.Register("tok-" + subject, new GoogleIdentity(subject, email.ToLowerInvariant(), true, "Google Person"));
        var response = await PostAsync("/api/v1/auth/google", new { idToken = "tok-" + subject });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (email, await JsonAsync(response));
    }

    [Fact]
    public async Task Given_GoogleOnlyAccount_When_RequestCodeAndSetPassword_Then_PasswordWorksAndSessionsAreReplaced()
    {
        var (email, tokens) = await GoogleOnlyAsync("set-pw");
        Assert.False((await JsonAsync(await GetAsync("/api/v1/me", Access(tokens)))).GetProperty("hasPassword").GetBoolean());
        await AssertProblemAsync(await PutAsync("/api/v1/me/password", new { currentPassword = Password, newPassword = OtherPassword }, Access(tokens)), 409, "PASSWORD_NOT_SET");

        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync("/api/v1/me/password/request-code", new { }, Access(tokens))).StatusCode);
        var code = Mail.LastCodeFor(email);
        var wrong = code == "000000" ? "111111" : "000000";
        await AssertProblemAsync(await PostAsync("/api/v1/me/password", new { code = wrong, newPassword = OtherPassword }, Access(tokens)), 400, "INVALID_OTP");
        var set = await PostAsync("/api/v1/me/password", new { code, newPassword = OtherPassword }, Access(tokens));

        Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        var fresh = await JsonAsync(set);
        await AssertProblemAsync(await GetAsync("/api/v1/me", Access(tokens)), 401, "UNAUTHENTICATED");
        Assert.True((await JsonAsync(await GetAsync("/api/v1/me", Access(fresh)))).GetProperty("hasPassword").GetBoolean());
        await LoginOkAsync(email, OtherPassword);
        Assert.Contains("Auth.PasswordSet", await WithDbAsync(db => db.AuditLogs.Select(a => a.Action).ToListAsync()));
    }

    [Fact]
    public async Task Given_AccountWithPassword_When_RequestCodeOrSetPassword_Then_409()
    {
        var (_, _, tokens) = await SignedInAsync();

        await AssertProblemAsync(await PostAsync("/api/v1/me/password/request-code", new { }, Access(tokens)), 409, "PASSWORD_ALREADY_SET");
        await AssertProblemAsync(await PostAsync("/api/v1/me/password", new { code = "123456", newPassword = OtherPassword }, Access(tokens)), 409, "PASSWORD_ALREADY_SET");
    }

    // ---------------- sessions ----------------

    [Fact]
    public async Task Given_TwoDevices_When_ListSessions_Then_BothListedAndCurrentFlaggedFromTheToken()
    {
        var (email, _, mine) = await SignedInAsync();
        Client.DefaultRequestHeaders.UserAgent.ParseAdd("DigitalVaultTest/1.0");
        var theirs = await LoginOkAsync(email);

        var response = await GetAsync("/api/v1/me/sessions", Access(mine));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var list = (await JsonAsync(response)).EnumerateArray().ToList();
        Assert.Equal(2, list.Count);
        var currentSid = new JsonWebToken(Access(mine)).GetClaim("sid").Value;
        var current = Assert.Single(list, s => s.GetProperty("isCurrent").GetBoolean());
        Assert.Equal(currentSid, current.GetProperty("id").GetGuid().ToString("N"));
        Assert.Contains(list, s => s.GetProperty("userAgent").GetString() == "DigitalVaultTest/1.0");
        foreach (var s in list)
        {
            Assert.True(s.GetProperty("expiresAt").GetDateTime() > s.GetProperty("createdAt").GetDateTime());
            Assert.True(s.TryGetProperty("ip", out _));
            Assert.True(s.TryGetProperty("lastUsedAt", out _));
        }

        Assert.DoesNotContain("tokenHash", await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Refresh(theirs), await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Given_RefreshedSession_When_ListSessions_Then_StillOneSessionWithOriginalCreatedAt()
    {
        var (_, _, tokens) = await SignedInAsync();
        Time.Advance(TimeSpan.FromMinutes(5));
        var refreshed = await JsonAsync(await PostAsync("/api/v1/auth/refresh", new { refreshToken = Refresh(tokens) }));

        var list = (await JsonAsync(await GetAsync("/api/v1/me/sessions", Access(refreshed)))).EnumerateArray().ToList();

        var session = Assert.Single(list);
        Assert.True(session.GetProperty("lastUsedAt").GetDateTime() > session.GetProperty("createdAt").GetDateTime());
    }

    [Fact]
    public async Task Given_OtherDevice_When_RevokeItsSession_Then_OnlyThatSessionDies()
    {
        var (email, _, mine) = await SignedInAsync();
        var theirs = await LoginOkAsync(email);
        var theirSid = new JsonWebToken(Access(theirs)).GetClaim("sid").Value;
        var theirId = Guid.ParseExact(theirSid, "N");

        var revoke = await DeleteAsync($"/api/v1/me/sessions/{theirId}", Access(mine));

        Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);
        await AssertProblemAsync(await PostAsync("/api/v1/auth/refresh", new { refreshToken = Refresh(theirs) }), 401, "INVALID_REFRESH_TOKEN");
        Assert.Equal(HttpStatusCode.OK, (await PostAsync("/api/v1/auth/refresh", new { refreshToken = Refresh(mine) })).StatusCode);
        Assert.Single((await JsonAsync(await GetAsync("/api/v1/me/sessions", Access(mine)))).EnumerateArray());
        Assert.Equal(RefreshTokenRevokedReason.SessionRevoked,
            await WithDbAsync(db => db.RefreshTokens.Where(t => t.FamilyId == theirId).Select(t => t.RevokedReason).SingleAsync()));
        Assert.Contains("Auth.SessionRevoked", await WithDbAsync(db => db.AuditLogs.Select(a => a.Action).ToListAsync()));
    }

    [Fact]
    public async Task Given_AnotherUsersSession_When_Revoke_Then_404AndTheSessionSurvives()
    {
        var (_, _, alice) = await SignedInAsync();
        var (_, _, bob) = await SignedInAsync();
        var bobId = Guid.ParseExact(new JsonWebToken(Access(bob)).GetClaim("sid").Value, "N");

        await AssertProblemAsync(await DeleteAsync($"/api/v1/me/sessions/{bobId}", Access(alice)), 404, "NOT_FOUND");
        await AssertProblemAsync(await DeleteAsync($"/api/v1/me/sessions/{Guid.NewGuid()}", Access(alice)), 404, "NOT_FOUND");

        Assert.Equal(HttpStatusCode.OK, (await PostAsync("/api/v1/auth/refresh", new { refreshToken = Refresh(bob) })).StatusCode);
        // Alice never sees Bob's session either.
        var aliceList = (await JsonAsync(await GetAsync("/api/v1/me/sessions", Access(alice)))).EnumerateArray().ToList();
        Assert.DoesNotContain(aliceList, s => s.GetProperty("id").GetGuid() == bobId);
    }

    [Fact]
    public async Task Given_OwnCurrentSession_When_Revoke_Then_ItsRefreshTokenIsDead()
    {
        var (_, _, tokens) = await SignedInAsync();
        var id = Guid.ParseExact(new JsonWebToken(Access(tokens)).GetClaim("sid").Value, "N");

        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAsync($"/api/v1/me/sessions/{id}", Access(tokens))).StatusCode);

        await AssertProblemAsync(await PostAsync("/api/v1/auth/refresh", new { refreshToken = Refresh(tokens) }), 401, "INVALID_REFRESH_TOKEN");
        // The revoked session's access token stops working at once (it is no longer 404 on the same session: it is 401).
        await AssertProblemAsync(await DeleteAsync($"/api/v1/me/sessions/{id}", Access(tokens)), 401, "UNAUTHENTICATED");
    }

    [Fact]
    public async Task Given_NonGuidSessionId_When_Revoke_Then_404NotServerError()
    {
        var (_, _, tokens) = await SignedInAsync();

        var response = await DeleteAsync("/api/v1/me/sessions/not-a-guid", Access(tokens));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Given_ExpiredSession_When_ListSessions_Then_NotListed()
    {
        var (email, _, _) = await SignedInAsync();
        Time.Advance(TimeSpan.FromDays(8)); // the refresh token lives 7 days

        var fresh = await LoginOkAsync(email);

        var list = (await JsonAsync(await GetAsync("/api/v1/me/sessions", Access(fresh)))).EnumerateArray().ToList();
        var only = Assert.Single(list);
        Assert.True(only.GetProperty("isCurrent").GetBoolean());
    }
}
