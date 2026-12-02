using System.Net;
using System.Net.Http.Json;
using DigitalVault.Tests.TestInfrastructure;

namespace DigitalVault.Tests.Integration;

/// <summary>
/// ReverseProxy:ClientIpHeader on. TestServer has no connection address (null), so only the forwarded header can give a
/// request an address; requests without it share the "unknown" bucket.
/// </summary>
public sealed class ReverseProxyEnabledTests : AuthTestBase
{
    private const string Header = "CF-Connecting-IP";

    protected override IDictionary<string, string?>? ConfigOverrides => new Dictionary<string, string?>
    {
        ["ReverseProxy:ClientIpHeader"] = Header,
        ["RateLimiting:Auth:PermitLimit"] = "2",
    };

    private async Task<HttpStatusCode> GoogleAsync(string? clientIp, string? xForwardedFor = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/google")
        {
            Content = JsonContent.Create(new { idToken = "bad" }),
        };
        if (clientIp is not null) request.Headers.Add(Header, clientIp);
        if (xForwardedFor is not null) request.Headers.Add("X-Forwarded-For", xForwardedFor);
        using var response = await Client.SendAsync(request);
        return response.StatusCode;
    }

    [Fact]
    public async Task Given_HeaderConfigured_When_DifferentClientIps_Then_SeparateBuckets_AndSameIpIsLimited()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, await GoogleAsync("203.0.113.1"));
        Assert.Equal(HttpStatusCode.Unauthorized, await GoogleAsync("203.0.113.1"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await GoogleAsync("203.0.113.1"));

        // Another client is unaffected.
        Assert.Equal(HttpStatusCode.Unauthorized, await GoogleAsync("203.0.113.2"));
    }

    [Fact]
    public async Task Given_HeaderConfigured_When_XForwardedForChanges_Then_StillLimited()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, await GoogleAsync("203.0.113.5", "198.51.100.1"));
        Assert.Equal(HttpStatusCode.Unauthorized, await GoogleAsync("203.0.113.5", "198.51.100.2"));

        Assert.Equal(HttpStatusCode.TooManyRequests, await GoogleAsync("203.0.113.5", "198.51.100.3"));
        // Spoofed X-Forwarded-For without the trusted header does not give a fresh bucket to the limited client either way.
        Assert.Equal(HttpStatusCode.Unauthorized, await GoogleAsync(null, "203.0.113.5"));
        Assert.Equal(HttpStatusCode.Unauthorized, await GoogleAsync(null, "203.0.113.6"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await GoogleAsync(null, "203.0.113.7"));
    }
}

/// <summary>Setting empty: the middleware is not added and the proxy header is ignored.</summary>
public sealed class ReverseProxyDisabledTests : AuthTestBase
{
    protected override IDictionary<string, string?>? ConfigOverrides => new Dictionary<string, string?>
    {
        ["ReverseProxy:ClientIpHeader"] = "",
        ["RateLimiting:Auth:PermitLimit"] = "2",
    };

    [Fact]
    public async Task Given_SettingEmpty_When_ClientIpHeaderChanges_Then_StillLimited()
    {
        for (var i = 0; i < 2; i++)
        {
            using var ok = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/google") { Content = JsonContent.Create(new { idToken = "bad" }) };
            ok.Headers.Add("CF-Connecting-IP", $"203.0.113.{i + 1}");
            Assert.Equal(HttpStatusCode.Unauthorized, (await Client.SendAsync(ok)).StatusCode);
        }

        using var limited = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/google") { Content = JsonContent.Create(new { idToken = "bad" }) };
        limited.Headers.Add("CF-Connecting-IP", "203.0.113.99");
        limited.Headers.Add("X-Forwarded-For", "198.51.100.9");
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Client.SendAsync(limited)).StatusCode);
    }

    [Fact]
    public async Task Given_SettingEmpty_When_ForwardedProtoHttps_Then_HstsNotAdded()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://api.example.test/health");
        request.Headers.Add("X-Forwarded-Proto", "https");

        using var response = await Client.SendAsync(request);

        Assert.False(response.Headers.Contains("Strict-Transport-Security"));
    }
}

public sealed class ReverseProxyHostTests
{
    private const string DummyConn =
        "Host=localhost;Port=1;Database=dv_never_connected;Username=unused;Password=unused;Timeout=1";

    private static AuthApiFactory Host(string header)
        => new(DummyConn, new FixedTimeProvider(DateTime.UtcNow), new FakeEmailSender(),
            new Dictionary<string, string?> { ["Database:MigrateOnStartup"] = "false", ["ReverseProxy:ClientIpHeader"] = header });

    [Theory]
    [InlineData("X-Forwarded-For")]
    [InlineData("x-forwarded-for")]
    [InlineData("Bad Header")]
    public void Given_InvalidClientIpHeader_When_Start_Then_FailsFast(string header)
    {
        using var factory = Host(header);

        var ex = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains("ReverseProxy:ClientIpHeader", ex.ToString());
    }

    [Fact]
    public async Task Given_HeaderConfigured_When_ForwardedProtoHttps_Then_RequestIsHttps_AndHstsAppears()
    {
        await using var factory = Host("CF-Connecting-IP");
        using var client = factory.CreateClient();

        using var plain = new HttpRequestMessage(HttpMethod.Get, "http://api.example.test/health");
        using var plainResponse = await client.SendAsync(plain);
        Assert.False(plainResponse.Headers.Contains("Strict-Transport-Security"));

        using var forwarded = new HttpRequestMessage(HttpMethod.Get, "http://api.example.test/health");
        forwarded.Headers.Add("CF-Connecting-IP", "203.0.113.1");
        forwarded.Headers.Add("X-Forwarded-Proto", "https");
        using var response = await client.SendAsync(forwarded);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.Contains("Strict-Transport-Security"));
    }
}
