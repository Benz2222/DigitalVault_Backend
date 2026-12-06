using System.Security.Claims;
using System.Text;
using DigitalVault.API.ExceptionHandling;
using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.Interfaces;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace DigitalVault.API.Authentication;

/// <summary>
/// JWT Bearer settings resolved from the FINAL configuration (options pattern). Every request additionally checks the
/// user in the database: Active, matching security stamp; roles are replaced with the CURRENT ones.
/// </summary>
internal sealed class ConfigureJwtBearer : IConfigureNamedOptions<JwtBearerOptions>
{
    private readonly JwtOptions _jwt;
    private readonly TimeProvider _time;

    public ConfigureJwtBearer(IOptions<JwtOptions> jwt, TimeProvider time)
    {
        _jwt = jwt.Value;
        _time = time;
    }

    public void Configure(JwtBearerOptions options) => Configure(JwtBearerDefaults.AuthenticationScheme, options);

    public void Configure(string? name, JwtBearerOptions options)
    {
        if (name != JwtBearerDefaults.AuthenticationScheme)
        {
            return;
        }

        options.MapInboundClaims = false;
        options.SaveToken = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = _jwt.Issuer,
            ValidateAudience = true,
            ValidAudience = _jwt.Audience,
            ValidateLifetime = true,
            RequireExpirationTime = true,
            RequireSignedTokens = true,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_jwt.SigningKey)),
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ClockSkew = TimeSpan.FromSeconds(_jwt.ClockSkewSeconds),
            NameClaimType = "sub",
            RoleClaimType = "role",
            LifetimeValidator = ValidateLifetime,
        };

        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                var accessToken = context.Request.Query["access_token"];
                var path = context.HttpContext.Request.Path;
                if (!string.IsNullOrEmpty(accessToken) && path.StartsWithSegments("/hubs"))
                {
                    context.Token = accessToken;
                }

                return Task.CompletedTask;
            },
            OnTokenValidated = OnTokenValidatedAsync,
            OnChallenge = async context =>
            {
                context.HandleResponse();
                context.Response.Headers.WWWAuthenticate = "Bearer";
                await ProblemResponses.WriteAsync(context.HttpContext, StatusCodes.Status401Unauthorized,
                    "Unauthorized", "UNAUTHENTICATED");
            },
            OnForbidden = context => ProblemResponses.WriteAsync(context.HttpContext, StatusCodes.Status403Forbidden,
                "Forbidden", "FORBIDDEN"),
        };
    }

    /// <summary>Lifetime check against the shared TimeProvider (so tests and IClock agree on the current time).</summary>
    private bool ValidateLifetime(DateTime? notBefore, DateTime? expires, SecurityToken token, TokenValidationParameters parameters)
    {
        if (expires is null)
        {
            return false;
        }

        var now = _time.GetUtcNow().UtcDateTime;
        var skew = parameters.ClockSkew;
        return (notBefore is null || notBefore.Value <= now + skew) && expires.Value > now - skew;
    }

    private static async Task OnTokenValidatedAsync(TokenValidatedContext context)
    {
        var principal = context.Principal;
        if (principal?.Identity is not ClaimsIdentity identity
            || !int.TryParse(principal.FindFirstValue("sub"), out var userId)
            || !Guid.TryParse(principal.FindFirstValue("sstamp"), out var stamp)
            || !Guid.TryParse(principal.FindFirstValue("sid"), out var sessionId))
        {
            context.Fail("Invalid token claims.");
            return;
        }

        var service = context.HttpContext.RequestServices.GetRequiredService<ITokenValidationService>();
        var roles = await service.ValidateAsync(userId, stamp, sessionId, context.HttpContext.RequestAborted);
        if (roles is null)
        {
            context.Fail("Token is no longer valid.");
            return;
        }

        foreach (var stale in identity.FindAll("role").ToList())
        {
            identity.RemoveClaim(stale);
        }

        foreach (var role in roles)
        {
            identity.AddClaim(new Claim("role", role));
        }
    }
}
