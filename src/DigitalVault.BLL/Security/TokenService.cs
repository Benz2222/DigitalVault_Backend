using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.Interfaces;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace DigitalVault.BLL.Security;

/// <summary>Issues HS256 access tokens and opaque refresh tokens.</summary>
public sealed class TokenService : ITokenService
{
    public const string SecurityStampClaim = "sstamp";
    public const string SessionClaim = "sid";

    private readonly JwtOptions _options;
    private readonly JsonWebTokenHandler _handler = new();
    private readonly SigningCredentials _credentials;

    public TokenService(IOptions<JwtOptions> options)
    {
        _options = options.Value;
        _credentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_options.SigningKey)), SecurityAlgorithms.HmacSha256);
    }

    public AccessTokenResult CreateAccessToken(int userId, string email, Guid securityStamp, IEnumerable<string> roles, Guid sessionId, DateTime now)
    {
        var expires = now.AddMinutes(_options.AccessTokenMinutes);
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, userId.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new(JwtRegisteredClaimNames.Email, email),
            new(SecurityStampClaim, securityStamp.ToString("N")),
            new(SessionClaim, sessionId.ToString("N")),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
        };
        claims.AddRange(roles.Select(r => new Claim("role", r)));

        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = _options.Issuer,
            Audience = _options.Audience,
            Subject = new ClaimsIdentity(claims),
            IssuedAt = now,
            NotBefore = now,
            Expires = expires,
            SigningCredentials = _credentials,
        };

        return new AccessTokenResult(_handler.CreateToken(descriptor), expires);
    }

    public RefreshTokenMaterial CreateRefreshToken(DateTime now)
    {
        var raw = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        return new RefreshTokenMaterial(raw, HashRefreshToken(raw), now.AddDays(_options.RefreshTokenDays));
    }

    public string HashRefreshToken(string rawToken)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken)));
}
