using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.Tests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.Tests.Integration;

/// <summary>Token lifecycle, revocation and what is (not) stored in the database.</summary>
public sealed class AuthSecurityTests : AuthTestBase
{
    private async Task<(string Email, int UserId, string Access, string Refresh)> SignedInAsync()
    {
        var email = NewEmail();
        var registered = await RegisterVerifiedAsync(email);
        var tokens = await LoginOkAsync(email);
        return (email, registered.GetProperty("userId").GetInt32(),
            tokens.GetProperty("accessToken").GetString()!, tokens.GetProperty("refreshToken").GetString()!);
    }

    [Fact]
    public async Task Given_RotatedRefreshToken_When_ReplayedLater_Then_FamilyRevokedAuditedAnd401Reuse()
    {
        var s = await SignedInAsync();
        var rotated = await JsonAsync(await PostAsync("/api/v1/auth/refresh", new { refreshToken = s.Refresh }));
        var second = rotated.GetProperty("refreshToken").GetString()!;

        var replay = await PostAsync("/api/v1/auth/refresh", new { refreshToken = s.Refresh });

        await AssertProblemAsync(replay, 401, "REFRESH_TOKEN_REUSED");
        // The legitimate successor is dead too (whole family revoked) and the revocation was committed.
        await AssertProblemAsync(await PostAsync("/api/v1/auth/refresh", new { refreshToken = second }), 401, "INVALID_REFRESH_TOKEN");
        var tokens = await WithDbAsync(db => db.RefreshTokens.Where(t => t.UserId == s.UserId).ToListAsync());
        Assert.Equal(2, tokens.Count);
        Assert.All(tokens, t => Assert.NotNull(t.RevokedAt));
        Assert.Contains(tokens, t => t.RevokedReason == RefreshTokenRevokedReason.ReuseDetected);
        Assert.Contains(tokens, t => t.RevokedReason == RefreshTokenRevokedReason.Rotated);
        Assert.Single(tokens.Select(t => t.FamilyId).Distinct());
        Assert.Equal(1, await WithDbAsync(db => db.AuditLogs.CountAsync(a => a.Action == "Auth.RefreshTokenReuseDetected" && a.UserId == s.UserId)));
    }

    [Fact]
    public async Task Given_SameRefreshTokenUsedConcurrently_When_Refresh_Then_ExactlyOneSucceedsNoServerError()
    {
        var s = await SignedInAsync();

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
            PostAsync("/api/v1/auth/refresh", new { refreshToken = s.Refresh })));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.DoesNotContain(responses, r => (int)r.StatusCode >= 500);
        Assert.All(responses.Where(r => r.StatusCode != HttpStatusCode.OK), r => Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode));

        // Losers get a stable 401 code. A duplicate that lands after the winner committed is indistinguishable from a replay
        // and revokes the family by design, so the winner token is deliberately not asserted to survive.
        foreach (var loser in responses.Where(r => r.StatusCode != HttpStatusCode.OK))
        {
            var code = (await JsonAsync(loser)).GetProperty("code").GetString();
            Assert.Contains(code, new[] { "INVALID_REFRESH_TOKEN", "REFRESH_TOKEN_REUSED" });
        }
    }

    [Fact]
    public async Task Given_ExpiredRefreshToken_When_Refresh_Then_Invalid()
    {
        var s = await SignedInAsync();
        Time.Advance(TimeSpan.FromDays(7) + TimeSpan.FromSeconds(1));

        await AssertProblemAsync(await PostAsync("/api/v1/auth/refresh", new { refreshToken = s.Refresh }), 401, "INVALID_REFRESH_TOKEN");
    }

    [Fact]
    public async Task Given_UserBecomesLocked_When_RefreshOrUseToken_Then_Rejected()
    {
        var s = await SignedInAsync();
        await WithDbAsync(async db =>
        {
            var user = await db.Users.SingleAsync(u => u.UserId == s.UserId);
            user.Status = UserStatus.Locked;
            await db.SaveChangesAsync();
        });

        await AssertProblemAsync(await GetAsync("/api/v1/me", s.Access), 401, "UNAUTHENTICATED");
        await AssertProblemAsync(await PostAsync("/api/v1/auth/refresh", new { refreshToken = s.Refresh }), 401, "INVALID_REFRESH_TOKEN");
    }

    [Fact]
    public async Task Given_SecurityStampChanged_When_UsingOldAccessToken_Then_401()
    {
        var s = await SignedInAsync();
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/api/v1/me", s.Access)).StatusCode);

        await WithDbAsync(async db =>
        {
            var user = await db.Users.SingleAsync(u => u.UserId == s.UserId);
            user.SecurityStamp = Guid.NewGuid();
            await db.SaveChangesAsync();
        });

        await AssertProblemAsync(await GetAsync("/api/v1/me", s.Access), 401, "UNAUTHENTICATED");
        // A fresh login carries the new stamp.
        var fresh = await LoginOkAsync(s.Email);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/api/v1/me", fresh.GetProperty("accessToken").GetString())).StatusCode);
    }

    [Fact]
    public async Task Given_RolesChangedInDatabase_When_CallingMe_Then_CurrentRolesAreReturnedNotTokenRoles()
    {
        var s = await SignedInAsync();
        await WithDbAsync(async db =>
        {
            var user = await db.Users.Include(u => u.Roles).SingleAsync(u => u.UserId == s.UserId);
            user.Roles.Add(await db.Roles.SingleAsync(r => r.RoleName == "Beneficiary"));
            await db.SaveChangesAsync();
        });

        var me = await JsonAsync(await GetAsync("/api/v1/me", s.Access));

        Assert.Equal(["Beneficiary", "Owner"], me.GetProperty("roles").EnumerateArray().Select(r => r.GetString()).OrderBy(x => x));
    }

    [Fact]
    public async Task Given_ExpiredOrForgedAccessToken_When_CallingMe_Then_401()
    {
        var s = await SignedInAsync();
        static string B64(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/api/v1/me", s.Access)).StatusCode);

        // alg=none with the genuine, still valid payload (only the algorithm differs) and a tampered signature must both fail.
        var parts = s.Access.Split('.');
        var none = $"{B64("{\"alg\":\"none\",\"typ\":\"JWT\"}")}.{parts[1]}.";
        await AssertProblemAsync(await GetAsync("/api/v1/me", none), 401, "UNAUTHENTICATED");

        var tampered = $"{parts[0]}.{parts[1]}.{B64("AAAA")}";
        await AssertProblemAsync(await GetAsync("/api/v1/me", tampered), 401, "UNAUTHENTICATED");

        Time.Advance(TimeSpan.FromMinutes(15) + TimeSpan.FromSeconds(31));
        await AssertProblemAsync(await GetAsync("/api/v1/me", s.Access), 401, "UNAUTHENTICATED");
    }

    [Fact]
    public async Task Given_AccessToken_When_Decoded_Then_ContainsExpectedClaimsAndNoSecrets()
    {
        var s = await SignedInAsync();

        var payload = s.Access.Split('.')[1];
        payload = payload.Replace('-', '+').Replace('_', '/');
        payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
        using var doc = JsonDocument.Parse(Convert.FromBase64String(payload));
        var root = doc.RootElement;

        Assert.Equal(s.UserId.ToString(), root.GetProperty("sub").GetString());
        Assert.Equal(s.Email.ToLowerInvariant(), root.GetProperty("email").GetString());
        Assert.False(string.IsNullOrEmpty(root.GetProperty("jti").GetString()));
        Assert.False(string.IsNullOrEmpty(root.GetProperty("sstamp").GetString()));
        Assert.Equal("Owner", root.GetProperty("role").GetString());
        Assert.Equal(15 * 60, root.GetProperty("exp").GetInt64() - root.GetProperty("iat").GetInt64());
        Assert.DoesNotContain("password", root.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Given_FullFlow_When_InspectingDatabase_Then_NoPlainOtpPasswordOrRefreshTokenStored()
    {
        var email = NewEmail();
        var registered = await RegisterAsync(email);
        var code = Mail.LastCodeFor(email);
        await VerifyAsync(email);
        var tokens = await LoginOkAsync(email);
        var refresh = tokens.GetProperty("refreshToken").GetString()!;
        var access = tokens.GetProperty("accessToken").GetString()!;

        var challenge = await WithDbAsync(db => db.OtpChallenges.SingleAsync());
        Assert.Equal(64, challenge.CodeHash.Length);
        Assert.NotEqual(code, challenge.CodeHash);
        Assert.Matches("^[0-9a-f]{64}$", challenge.CodeHash);
        // Bound to user and purpose with a server key: a plain SHA-256 of the code must not match.
        Assert.NotEqual(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(code))), challenge.CodeHash);

        var stored = await WithDbAsync(db => db.RefreshTokens.SingleAsync());
        Assert.NotEqual(refresh, stored.TokenHash);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(refresh))), stored.TokenHash);
        Assert.True(stored.ExpiresAt >= Time.GetUtcNow().UtcDateTime.AddDays(7).AddMinutes(-1));
        Assert.Equal(registered.GetProperty("userId").GetInt32(), stored.UserId);

        var auth = await WithDbAsync(db => db.Authentications.SingleAsync());
        Assert.DoesNotContain(Password, auth.PasswordHash);
        Assert.NotEqual(Password, auth.PasswordHash);

        var audits = await WithDbAsync(db => db.AuditLogs.ToListAsync());
        Assert.NotEmpty(audits);
        foreach (var secret in new[] { code, refresh, access, Password })
        {
            Assert.DoesNotContain(audits, a =>
                (a.Action + a.Result + a.EntityType + a.Ipaddress).Contains(secret, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Given_NewlyRegisteredUser_When_InspectingAudit_Then_EntriesCarryActorAction_AndNoEmailInLog()
    {
        var email = NewEmail();
        var registered = await RegisterAsync(email);
        var userId = registered.GetProperty("userId").GetInt32();

        var entry = await WithDbAsync(db => db.AuditLogs.SingleAsync(a => a.Action == "Auth.Registered"));

        Assert.Equal(userId, entry.UserId);
        Assert.Equal(userId, entry.EntityId);
        Assert.Equal("Success", entry.Result);
        Assert.NotEqual(default, entry.Timestamp);
        Assert.DoesNotContain(email, entry.Action + entry.EntityType + entry.Ipaddress, StringComparison.OrdinalIgnoreCase);
    }

    // ---------------- CORS ----------------

    [Fact]
    public async Task Given_AllowlistedAndOtherOrigins_When_Preflight_Then_OnlyAllowlistedGetsHeaders()
    {
        async Task<HttpResponseMessage> Preflight(string origin)
        {
            using var request = new HttpRequestMessage(HttpMethod.Options, "/api/v1/auth/login");
            request.Headers.Add("Origin", origin);
            request.Headers.Add("Access-Control-Request-Method", "POST");
            request.Headers.Add("Access-Control-Request-Headers", "content-type");
            return await Client.SendAsync(request);
        }

        var allowed = await Preflight("https://app.example.com");
        Assert.True(allowed.Headers.TryGetValues("Access-Control-Allow-Origin", out var origins));
        Assert.Equal("https://app.example.com", origins!.Single());

        var denied = await Preflight("https://evil.example.com");
        Assert.False(denied.Headers.Contains("Access-Control-Allow-Origin"));

        using var simple = new HttpRequestMessage(HttpMethod.Get, "/health");
        simple.Headers.Add("Origin", "https://evil.example.com");
        Assert.False((await Client.SendAsync(simple)).Headers.Contains("Access-Control-Allow-Origin"));
    }
}

/// <summary>Rate limiting with a deliberately tiny budget.</summary>
public sealed class AuthRateLimitTests : AuthTestBase
{
    protected override IDictionary<string, string?>? ConfigOverrides => new Dictionary<string, string?>
    {
        ["RateLimiting:Auth:PermitLimit"] = "3",
        ["RateLimiting:Otp:PermitLimit"] = "2",
    };

    [Fact]
    public async Task Given_AuthLimitOfThree_When_FourthLoginInWindow_Then_429ProblemWithRetryAfter()
    {
        for (var i = 0; i < 3; i++)
        {
            await AssertProblemAsync(await LoginAsync(NewEmail()), 401, "INVALID_CREDENTIALS");
        }

        var limited = await LoginAsync(NewEmail());

        await AssertProblemAsync(limited, 429, "RATE_LIMITED");
        Assert.True(limited.Headers.Contains("Retry-After"));
        Assert.True(int.Parse(limited.Headers.GetValues("Retry-After").Single()) >= 1);
    }

    [Fact]
    public async Task Given_OtpLimitOfTwo_When_ThirdVerifyInWindow_Then_429_AndHealthIsNotLimited()
    {
        for (var i = 0; i < 2; i++)
        {
            await AssertProblemAsync(await PostAsync("/api/v1/auth/verify-email", new { email = NewEmail(), code = "123456" }), 400, "INVALID_OTP");
        }

        await AssertProblemAsync(await PostAsync("/api/v1/auth/verify-email", new { email = NewEmail(), code = "123456" }), 429, "RATE_LIMITED");
        Assert.Equal(HttpStatusCode.OK, (await Client.GetAsync("/health")).StatusCode);
    }

    [Fact]
    public async Task Given_SpoofedForwardedForHeader_When_ExceedingLimit_Then_StillLimited()
    {
        for (var i = 0; i < 3; i++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
            {
                Content = JsonContent(new { email = NewEmail(), password = "x" }),
            };
            request.Headers.Add("X-Forwarded-For", $"10.0.0.{i}");
            await Client.SendAsync(request);
        }

        using var spoofed = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
        {
            Content = JsonContent(new { email = NewEmail(), password = "x" }),
        };
        spoofed.Headers.Add("X-Forwarded-For", "10.9.9.9");

        Assert.Equal(HttpStatusCode.TooManyRequests, (await Client.SendAsync(spoofed)).StatusCode);
    }

    private static System.Net.Http.Json.JsonContent JsonContent(object body) => System.Net.Http.Json.JsonContent.Create(body);
}
