using DigitalVault.BLL.Common;
using DigitalVault.BLL.DTOs.Auth;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Mapping;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;

namespace DigitalVault.BLL.Services.Auth;

/// <summary>Creates a session = access token + refresh token of one family. Joins the caller's unit of work.</summary>
public sealed class SessionIssuer
{
    private const int UserAgentMax = 256;
    private const int IpMax = 45;

    private readonly ITokenService _tokens;
    private readonly IRefreshTokenRepository _refreshTokens;
    private readonly ICurrentUser _currentUser;

    public SessionIssuer(ITokenService tokens, IRefreshTokenRepository refreshTokens, ICurrentUser currentUser)
    {
        _tokens = tokens;
        _refreshTokens = refreshTokens;
        _currentUser = currentUser;
    }

    /// <summary>The user must be tracked with Roles loaded and its SecurityStamp must already be final.</summary>
    public (TokenResponse Response, RefreshToken Refresh) Issue(User user, Guid familyId, DateTime now)
    {
        var dto = user.ToDto();
        var access = _tokens.CreateAccessToken(user.UserId, user.Email, user.SecurityStamp, dto.Roles, familyId, now);
        var material = _tokens.CreateRefreshToken(now);
        var entity = new RefreshToken
        {
            UserId = user.UserId,
            TokenHash = material.TokenHash,
            FamilyId = familyId,
            ExpiresAt = material.ExpiresAt,
            CreatedByIp = Truncate(_currentUser.IpAddress, IpMax),
            UserAgent = Truncate(_currentUser.UserAgent, UserAgentMax),
            SecurityStamp = user.SecurityStamp,
        };
        _refreshTokens.Add(entity);
        return (new TokenResponse(access.Token, access.ExpiresAt, material.RawToken, material.ExpiresAt, dto), entity);
    }

    /// <summary>Revokes every live refresh token of the user (all sessions).</summary>
    public async Task RevokeAllAsync(int userId, RefreshTokenRevokedReason reason, DateTime now, CancellationToken ct)
    {
        foreach (var token in await _refreshTokens.GetUnrevokedByUserAsync(userId, ct))
        {
            token.RevokedAt = now;
            token.RevokedReason = reason;
        }
    }

    private static string? Truncate(string? value, int max)
        => TextUtil.TruncateOrNull(value, max);
}
