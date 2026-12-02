using System.Net;
using DigitalVault.Tests.TestInfrastructure;

namespace DigitalVault.Tests.Integration;

/// <summary>The otp policy covers the code-sending endpoints; the sensitive policy is counted per signed-in user.</summary>
public sealed class OtpRateLimitTests : AuthTestBase
{
    protected override IDictionary<string, string?>? ConfigOverrides => new Dictionary<string, string?>
    {
        ["RateLimiting:Otp:PermitLimit"] = "3",
        ["RateLimiting:Auth:PermitLimit"] = "3",
    };

    [Theory]
    [InlineData("/api/v1/auth/password/forgot")]
    [InlineData("/api/v1/auth/password/reset")]
    [InlineData("/api/v1/auth/2fa/verify")]
    [InlineData("/api/v1/auth/2fa/resend")]
    public async Task Given_OtpEndpoint_When_CalledPastTheLimit_Then_429WithRetryAfter(string path)
    {
        object body = path switch
        {
            "/api/v1/auth/password/forgot" => new { email = NewEmail() },
            "/api/v1/auth/password/reset" => new { email = NewEmail(), code = "123456", newPassword = Password },
            "/api/v1/auth/2fa/verify" => new { challengeId = "x", code = "123456" },
            _ => new { challengeId = "x" },
        };

        for (var i = 0; i < 3; i++)
        {
            Assert.NotEqual(HttpStatusCode.TooManyRequests, (await PostAsync(path, body)).StatusCode);
        }

        var limited = await PostAsync(path, body);

        await AssertProblemAsync(limited, 429, "RATE_LIMITED");
        Assert.True(limited.Headers.Contains("Retry-After"));
    }

    [Fact]
    public async Task Given_GoogleEndpoint_When_CalledPastTheAuthLimit_Then_429()
    {
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync("/api/v1/auth/google", new { idToken = "bad" })).StatusCode);
        }

        await AssertProblemAsync(await PostAsync("/api/v1/auth/google", new { idToken = "bad" }), 429, "RATE_LIMITED");
    }
}

public sealed class SensitiveRateLimitTests : AuthTestBase
{
    protected override IDictionary<string, string?>? ConfigOverrides => new Dictionary<string, string?>
    {
        ["RateLimiting:Sensitive:PermitLimit"] = "3",
        ["RateLimiting:Otp:PermitLimit"] = "2",
    };

    [Fact]
    public async Task Given_OneUserOverTheLimit_When_AnotherUserCallsTheSameEndpoint_Then_OnlyTheFirstIsLimited()
    {
        var alice = NewEmail();
        var bob = NewEmail();
        await RegisterVerifiedAsync(alice);
        await RegisterVerifiedAsync(bob);
        var aliceTokens = await LoginOkAsync(alice);
        var bobTokens = await LoginOkAsync(bob);
        var wrong = new { currentPassword = "Wrong-Password-1234567890", newPassword = "Another-Strong-Password-42" };

        for (var i = 0; i < 3; i++)
        {
            await AssertProblemAsync(await PutAsync("/api/v1/me/password", wrong, Access(aliceTokens)), 400, "INVALID_PASSWORD");
        }

        await AssertProblemAsync(await PutAsync("/api/v1/me/password", wrong, Access(aliceTokens)), 429, "RATE_LIMITED");
        await AssertProblemAsync(await PutAsync("/api/v1/me/password", wrong, Access(bobTokens)), 400, "INVALID_PASSWORD");
    }

    [Fact]
    public async Task Given_CodeRequestEndpoints_When_CalledPastTheOtpLimit_Then_429()
    {
        var email = NewEmail();
        await RegisterVerifiedAsync(email);
        var tokens = await LoginOkAsync(email);

        // Registration and verification already spent part of the per-IP budget, so count until the limiter answers.
        var limited = false;
        for (var i = 0; i < 6 && !limited; i++)
        {
            var path = i % 2 == 0 ? "/api/v1/me/password/request-code" : "/api/v1/me/2fa/email/setup";
            limited = (await PostAsync(path, new { }, Access(tokens))).StatusCode == HttpStatusCode.TooManyRequests;
        }

        Assert.True(limited);
        await AssertProblemAsync(await PostAsync("/api/v1/me/2fa/disable/request-code", new { }, Access(tokens)), 429, "RATE_LIMITED");
    }
}
