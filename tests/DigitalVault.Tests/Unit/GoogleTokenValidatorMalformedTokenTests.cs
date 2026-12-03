using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.Integrations;
using Microsoft.Extensions.Options;

namespace DigitalVault.Tests.Unit;

/// <summary>
/// Runs the real Google.Apis.Auth library (no network: every case fails while parsing, before the key fetch).
/// A malformed token must be "invalid" (null -> 401), never an unhandled exception (500).
/// </summary>
public sealed class GoogleTokenValidatorMalformedTokenTests
{
    private static string B64(string s) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(s))
        .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static TheoryData<string> MalformedTokens => new()
    {
        "aaa.bbb.ccc",
        "a.b.c",
        "a..b",
        "..",
        "a.b",
        "a.b.c.d",
        "a+/=.b+/=.c",
        "!!!!.????.****",
        $"{B64("not json")}.{B64("not json")}.sig",
        $"{B64("null")}.{B64("null")}.sig",
        $"{B64("[]")}.{B64("[]")}.sig",
        $"{B64("{\"alg\":\"RS256\",\"kid\":\"k\"}")}.{B64("{\"exp\":\"soon\",\"iat\":\"x\"}")}.sig",
        $"{B64("{\"alg\":1,\"kid\":[]}")}.{B64("{}")}.sig",
        $"{B64("{\"alg\":\"RS256\",\"kid\":\"k\"}")}.{B64("{")}.sig",
    };

    [Theory]
    [MemberData(nameof(MalformedTokens))]
    public async Task Given_MalformedToken_When_Validate_Then_ReturnsNull(string token)
    {
        var validator = new GoogleTokenValidator(
            Options.Create(new GoogleOptions { ClientId = "client.apps.googleusercontent.com" }));

        Assert.Null(await validator.ValidateAsync(token));
    }
}
