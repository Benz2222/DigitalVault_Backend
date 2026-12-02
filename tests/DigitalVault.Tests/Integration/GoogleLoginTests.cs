using System.Net;
using DigitalVault.BLL.Interfaces;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.Tests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.Tests.Integration;

/// <summary>Sign-in with a Google ID token (the validator is faked; no network).</summary>
public sealed class GoogleLoginTests : AuthTestBase
{
    private string Token(string name, string subject, string email, bool verified = true, string? displayName = "Google Person")
    {
        Google.Register(name, new GoogleIdentity(subject, email.ToLowerInvariant(), verified, displayName));
        return name;
    }

    private Task<HttpResponseMessage> GoogleAsync(string token) => PostAsync("/api/v1/auth/google", new { idToken = token });

    [Fact]
    public async Task Given_NewEmail_When_GoogleLogin_Then_ActiveOwnerWithoutPasswordAndSubjectMatchedNext()
    {
        var email = NewEmail();

        var first = await GoogleAsync(Token("t1", "sub-1", email));

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var body = await JsonAsync(first);
        Assert.Equal(["Owner"], body.GetProperty("user").GetProperty("roles").EnumerateArray().Select(r => r.GetString()));
        var user = await WithDbAsync(db => db.Users.Include(u => u.Authentication).SingleAsync(u => u.Email == email.ToLower()));
        Assert.Equal(UserStatus.Active, user.Status);
        Assert.Equal("Google Person", user.FullName);
        Assert.Null(user.Authentication);
        var link = await WithDbAsync(db => db.ExternalLogins.SingleAsync(l => l.UserId == user.UserId));
        Assert.Equal(("Google", "sub-1"), (link.Provider, link.ProviderSubject));
        // A password sign-in is impossible for this account.
        await AssertProblemAsync(await LoginAsync(email), 401, "INVALID_CREDENTIALS");

        // Second sign-in matches by (Google, sub) even if the token now carries a different email.
        var again = await GoogleAsync(Token("t2", "sub-1", NewEmail()));
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(user.UserId, (await JsonAsync(again)).GetProperty("user").GetProperty("id").GetInt32());
        Assert.Equal(1, await WithDbAsync(db => db.Users.CountAsync()));
        var actions = await WithDbAsync(db => db.AuditLogs.Select(a => a.Action).ToListAsync());
        Assert.Contains("Auth.GoogleLinked", actions);
        Assert.Contains("Auth.Registered", actions);
    }

    [Theory]
    [InlineData("unknown-token")]
    [InlineData("")]
    public async Task Given_InvalidToken_When_GoogleLogin_Then_401OrValidation(string token)
    {
        var response = await GoogleAsync(token);

        if (token.Length == 0)
        {
            await AssertProblemAsync(response, 400, "VALIDATION_FAILED");
        }
        else
        {
            await AssertProblemAsync(response, 401, "INVALID_GOOGLE_TOKEN");
        }
    }

    [Fact]
    public async Task Given_UnverifiedGoogleEmail_When_GoogleLogin_Then_Rejected_AndNothingCreated()
    {
        var email = NewEmail();

        var response = await GoogleAsync(Token("t", "sub-u", email, verified: false));

        await AssertProblemAsync(response, 401, "INVALID_GOOGLE_TOKEN");
        Assert.Equal(0, await WithDbAsync(db => db.Users.CountAsync()));
    }

    [Fact]
    public async Task Given_ExistingActiveAccount_When_GoogleLogin_Then_LinkedAndOwnerIsNotified()
    {
        var email = NewEmail();
        await RegisterVerifiedAsync(email);

        var response = await GoogleAsync(Token("t", "sub-link", email));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, await WithDbAsync(db => db.ExternalLogins.CountAsync()));
        Assert.Contains(Mail.Sent, m => m.ToAddress == email.ToLowerInvariant() && m.Subject.Contains("Google account was linked"));
        await LoginOkAsync(email); // the password still works
        var me = await JsonAsync(await GetAsync("/api/v1/me", Access(await JsonAsync(response))));
        Assert.True(me.GetProperty("hasPassword").GetBoolean());
        Assert.True(me.GetProperty("googleLinked").GetBoolean());
    }

    [Fact]
    public async Task Given_AccountLinkedToAnotherGoogleSubject_When_GoogleLoginWithNewSubject_Then_409AndNoRelink()
    {
        var email = NewEmail();
        await GoogleAsync(Token("a", "sub-a", email));

        var response = await GoogleAsync(Token("b", "sub-b", email));

        await AssertProblemAsync(response, 409, "GOOGLE_ACCOUNT_MISMATCH");
        Assert.Equal("sub-a", await WithDbAsync(db => db.ExternalLogins.Select(l => l.ProviderSubject).SingleAsync()));
    }

    [Fact]
    public async Task Given_PendingAccountPreRegisteredByAnotherPerson_When_OwnerSignsInWithGoogle_Then_RegistrantLosesEverything()
    {
        var victim = NewEmail();
        var registered = await RegisterAsync(victim, "Attacker-Chosen-Password-1"); // someone else pre-registers the victim's address
        var userId = registered.GetProperty("userId").GetInt32();
        var oldCode = Mail.LastCodeFor(victim);
        var oldStamp = await WithDbAsync(db => db.Users.Where(u => u.UserId == userId).Select(u => u.SecurityStamp).SingleAsync());
        await WithDbAsync(async db =>
        {
            db.TwoFactorAuths.Add(new TwoFactorAuth { UserId = userId, Method = TwoFactorMethod.Totp, SecretEncrypted = new byte[50], IsEnabled = true });
            db.TwoFactorRecoveryCodes.Add(new TwoFactorRecoveryCode { UserId = userId, CodeHash = new string('a', 64) });
            db.RefreshTokens.Add(new RefreshToken { UserId = userId, TokenHash = new string('b', 64), FamilyId = Guid.NewGuid(), ExpiresAt = DateTime.UtcNow.AddDays(1) });
            await db.SaveChangesAsync();
        });

        var response = await GoogleAsync(Token("t", "sub-victim", victim, displayName: "Real Owner"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var user = await WithDbAsync(db => db.Users.Include(u => u.Authentication).SingleAsync(u => u.UserId == userId));
        Assert.Equal(UserStatus.Active, user.Status);
        Assert.Equal("Real Owner", user.FullName);
        Assert.Null(user.Authentication); // the attacker's password is gone
        Assert.NotEqual(oldStamp, user.SecurityStamp);
        Assert.False(await WithDbAsync(db => db.TwoFactorAuths.AnyAsync(t => t.UserId == userId)));
        Assert.False(await WithDbAsync(db => db.TwoFactorRecoveryCodes.AnyAsync(t => t.UserId == userId)));
        Assert.Equal(1, await WithDbAsync(db => db.RefreshTokens.CountAsync(t => t.UserId == userId && t.TokenHash == new string('b', 64) && t.RevokedAt != null)));
        Assert.False(await WithDbAsync(db => db.OtpChallenges.AnyAsync(c => c.UserId == userId && c.ConsumedAt == null)));
        Assert.Contains("Auth.PendingAccountCleared", await WithDbAsync(db => db.AuditLogs.Select(a => a.Action).ToListAsync()));

        // The registrant can neither sign in with the password nor use the old verification code.
        await AssertProblemAsync(await LoginAsync(victim, "Attacker-Chosen-Password-1"), 401, "INVALID_CREDENTIALS");
        await AssertProblemAsync(await PostAsync("/api/v1/auth/verify-email", new { email = victim, code = oldCode }), 400, "INVALID_OTP");
        // No "your Google account was linked" warning: nobody had a working account to warn.
        Assert.DoesNotContain(Mail.Sent, m => m.Subject.Contains("Google account was linked"));
    }

    [Theory]
    [InlineData(UserStatus.Locked)]
    [InlineData(UserStatus.Disabled)]
    public async Task Given_LockedOrDisabledAccount_When_GoogleLogin_Then_AccountDisabledAndNothingLinked(UserStatus status)
    {
        var email = NewEmail();
        await RegisterVerifiedAsync(email);
        await WithDbAsync(async db =>
        {
            (await db.Users.SingleAsync(u => u.Email == email.ToLower())).Status = status;
            await db.SaveChangesAsync();
        });

        await AssertProblemAsync(await GoogleAsync(Token("t", "sub-d", email)), 401, "ACCOUNT_DISABLED");
        Assert.Equal(0, await WithDbAsync(db => db.ExternalLogins.CountAsync()));

        // A linked account that is disabled later is refused too.
        var linked = NewEmail();
        await GoogleAsync(Token("l", "sub-l", linked));
        await WithDbAsync(async db =>
        {
            (await db.Users.SingleAsync(u => u.Email == linked.ToLower())).Status = status;
            await db.SaveChangesAsync();
        });
        await AssertProblemAsync(await GoogleAsync("l"), 401, "ACCOUNT_DISABLED");
    }

    [Fact]
    public async Task Given_TwoFactorEnabled_When_GoogleLogin_Then_ChallengeInsteadOfTokens()
    {
        var email = NewEmail();
        var first = await JsonAsync(await GoogleAsync(Token("t", "sub-2fa", email)));
        var userId = first.GetProperty("user").GetProperty("id").GetInt32();
        await WithDbAsync(async db =>
        {
            db.TwoFactorAuths.Add(new TwoFactorAuth { UserId = userId, Method = TwoFactorMethod.Email, IsEnabled = true });
            await db.SaveChangesAsync();
        });

        var response = await GoogleAsync("t");

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var raw = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("accessToken", raw);
        Assert.Contains("\"method\":\"Email\"", raw);
        Assert.Equal(1, await WithDbAsync(db => db.RefreshTokens.CountAsync())); // only the first (pre-2FA) sign-in
    }

    [Fact]
    public async Task Given_ConcurrentFirstLogins_When_GoogleLogin_Then_OneAccountAndNoServerError()
    {
        var email = NewEmail();
        Token("t", "sub-race", email);
        Google.Rendezvous = new Barrier(6);

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(() => GoogleAsync("t"))));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal(1, await WithDbAsync(db => db.Users.CountAsync(u => u.Email == email.ToLower())));
        Assert.Equal(1, await WithDbAsync(db => db.ExternalLogins.CountAsync()));
    }

    [Fact]
    public async Task Given_ConcurrentLinkOfExistingAccount_When_GoogleLogin_Then_OneLinkAndNoServerError()
    {
        var email = NewEmail();
        await RegisterVerifiedAsync(email);
        Token("t", "sub-race2", email);
        Google.Rendezvous = new Barrier(6);

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(() => GoogleAsync("t"))));

        foreach (var r in responses)
        {
            Assert.True(r.StatusCode == HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
        }

        Assert.Equal(1, await WithDbAsync(db => db.ExternalLogins.CountAsync()));
    }
}

/// <summary>No Google client id configured: the app starts and the endpoint answers 503.</summary>
public sealed class GoogleNotConfiguredTests : AuthTestBase
{
    protected override IDictionary<string, string?>? ConfigOverrides => new Dictionary<string, string?> { ["Google:ClientId"] = "" };

    [Fact]
    public async Task Given_NoClientId_When_GoogleLogin_Then_503ButTheAppRuns()
    {
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/health")).StatusCode);
        Google.Register("t", new GoogleIdentity("s", "a@b.test", true, "A"));

        var response = await PostAsync("/api/v1/auth/google", new { idToken = "t" });

        await AssertProblemAsync(response, 503, "GOOGLE_LOGIN_NOT_CONFIGURED");
        Assert.Equal(0, await WithDbAsync(db => db.Users.CountAsync()));
    }
}
