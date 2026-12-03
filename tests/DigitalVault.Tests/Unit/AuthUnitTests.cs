using DigitalVault.BLL.Common;
using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.Integrations;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Security;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;

namespace DigitalVault.Tests.Unit;

public sealed class AuthUnitTests
{
    private static readonly JwtOptions Jwt = new()
    {
        SigningKey = new string('k', 40),
        Issuer = "issuer",
        Audience = "audience",
    };

    [Theory]
    [InlineData(11, false)]
    [InlineData(12, true)]
    [InlineData(128, true)]
    [InlineData(129, false)]
    public void Given_Length_When_ValidatePassword_Then_BoundaryUsesNamedMinimum(int length, bool ok)
    {
        var password = "a1" + new string('x', length - 2);

        Assert.Equal(ok, PasswordPolicy.Validate(password).Count == 0);
        Assert.Equal(12, PasswordPolicy.MinLength);
        Assert.Contains(PasswordPolicy.MinLength.ToString(), PasswordPolicy.LengthMessage);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("11111111111111111111111111")]
    public void Given_BadPassword_When_Validate_Then_Errors(string? password)
        => Assert.NotEmpty(PasswordPolicy.Validate(password));

    [Fact]
    public void Given_Password_When_HashAndVerify_Then_OnlyCorrectPasswordPasses()
    {
        var sut = new PasswordService();
        var hash = sut.Hash("Correct-Horse-Battery-9");

        Assert.NotEqual("Correct-Horse-Battery-9", hash);
        Assert.Equal(PasswordCheck.Success, sut.Verify(hash, "Correct-Horse-Battery-9"));
        Assert.Equal(PasswordCheck.Failed, sut.Verify(hash, "Correct-Horse-Battery-8"));
        Assert.Equal(PasswordCheck.Failed, sut.VerifyDummy("Correct-Horse-Battery-9"));
    }

    [Fact]
    public void Given_TokenService_When_CreateAccessToken_Then_Hs256WithExpectedClaimsAndLifetime()
    {
        var sut = new TokenService(Microsoft.Extensions.Options.Options.Create(Jwt));
        var now = new DateTime(2026, 12, 2, 8, 0, 0, DateTimeKind.Utc);
        var stamp = Guid.NewGuid();
        var sessionId = Guid.NewGuid();

        var result = sut.CreateAccessToken(42, "a@b.test", stamp, ["Owner", "Executor"], sessionId, now);

        var jwt = new JsonWebToken(result.Token);
        Assert.Equal("HS256", jwt.Alg);
        Assert.Equal("42", jwt.Subject);
        Assert.Equal("issuer", jwt.Issuer);
        Assert.Contains("audience", jwt.Audiences);
        Assert.Equal(stamp.ToString("N"), jwt.GetClaim("sstamp").Value);
        Assert.Equal(sessionId.ToString("N"), jwt.GetClaim("sid").Value);
        Assert.Equal(["Owner", "Executor"], jwt.Claims.Where(c => c.Type == "role").Select(c => c.Value));
        Assert.Equal(now.AddMinutes(15), result.ExpiresAt);
        Assert.Equal(now.AddMinutes(15), jwt.ValidTo);
        Assert.NotEqual(sut.CreateAccessToken(42, "a@b.test", stamp, ["Owner"], sessionId, now).Token, result.Token);
    }

    [Fact]
    public void Given_TokenService_When_CreateRefreshToken_Then_256BitRandomAndOnlyHashDerivable()
    {
        var sut = new TokenService(Microsoft.Extensions.Options.Options.Create(Jwt));
        var now = new DateTime(2026, 12, 2, 8, 0, 0, DateTimeKind.Utc);

        var a = sut.CreateRefreshToken(now);
        var b = sut.CreateRefreshToken(now);

        Assert.NotEqual(a.RawToken, b.RawToken);
        Assert.Equal(43, a.RawToken.Length); // 32 bytes, base64url without padding
        Assert.Equal(64, a.TokenHash.Length);
        Assert.Equal(a.TokenHash, sut.HashRefreshToken(a.RawToken));
        Assert.NotEqual(a.RawToken, a.TokenHash);
        Assert.Equal(now.AddDays(7), a.ExpiresAt);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("short", false)]
    [InlineData("0123456789012345678901234567890", false)]
    [InlineData("01234567890123456789012345678901", true)]
    public void Given_SigningKey_When_Validate_Then_Min32Bytes(string key, bool ok)
    {
        var options = new JwtOptions { SigningKey = key, Issuer = "i", Audience = "a" };

        Assert.Equal(ok, new JwtOptionsValidator().Validate(null, options).Succeeded);
        Assert.Equal(ok, new OtpOptionsValidator().Validate(null, new OtpOptions { HashKey = key }).Succeeded);
    }

    [Fact]
    public void Given_SmtpValidator_When_RequiredOrNot_Then_OnlyRequiredEnforcesHost()
    {
        var empty = new SmtpOptions();

        Assert.False(new SmtpOptionsValidator(required: true).Validate(null, empty).Succeeded);
        Assert.True(new SmtpOptionsValidator(required: false).Validate(null, empty).Succeeded);
        Assert.True(new SmtpOptionsValidator(required: true).Validate(null, new SmtpOptions { Host = "h", FromAddress = "a@b.test" }).Succeeded);
    }

    [Theory]
    [InlineData("  A.B@Example.COM ", "a.b@example.com")]
    [InlineData(null, "")]
    public void Given_Email_When_Normalize_Then_TrimmedLowerCased(string? input, string expected)
        => Assert.Equal(expected, EmailNormalizer.Normalize(input));

    [Fact]
    public void Given_RoleNames_Then_ExactlyTheFiveValidRoles_NoStaff()
        => Assert.Equal(["Admin", "Owner", "Executor", "Beneficiary", "LegalVerifier"], RoleNames.All);

    [Fact]
    public async Task Given_FileEmailSender_When_Send_Then_FileHasMailAndFailuresAreSwallowed()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"dv-unit-mail-{Guid.NewGuid():N}");
        try
        {
            var sut = new FileEmailSender(Microsoft.Extensions.Options.Options.Create(new EmailOptions { DropDirectory = directory }),
                NullLogger<FileEmailSender>.Instance);

            await sut.SendAsync(new EmailMessage("x@y.test", "Subject", "Your code is 123456"));

            var content = await File.ReadAllTextAsync(Assert.Single(Directory.GetFiles(directory)));
            Assert.Contains("123456", content);
            Assert.Contains("x@y.test", content);

            var blocked = new FileEmailSender(
                Microsoft.Extensions.Options.Options.Create(new EmailOptions { DropDirectory = Path.Combine(Directory.GetFiles(directory)[0], "sub") }),
                NullLogger<FileEmailSender>.Instance);
            await blocked.SendAsync(new EmailMessage("x@y.test", "Subject", "body")); // must not throw
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }
}
