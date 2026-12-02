using System.Security.Claims;
using DigitalVault.BLL.Common;

namespace DigitalVault.API.Authentication;

/// <summary>
/// <see cref="ICurrentUser"/> derived from the validated JWT principal only. The IP address is the direct connection
/// address as seen after the optional forwarded-headers middleware (enabled only by ReverseProxy:ClientIpHeader, which
/// reads one trusted edge header; X-Forwarded-For is deliberately not trusted).
/// </summary>
internal sealed class CurrentUser : ICurrentUser
{
    private readonly IHttpContextAccessor _accessor;

    public CurrentUser(IHttpContextAccessor accessor)
    {
        _accessor = accessor;
    }

    private ClaimsPrincipal? Principal => _accessor.HttpContext?.User;

    public bool IsAuthenticated => Principal?.Identity?.IsAuthenticated == true;

    public int? UserId
        => IsAuthenticated && int.TryParse(Principal!.FindFirstValue("sub"), out var id) ? id : null;

    public Guid? SessionId
        => IsAuthenticated && Guid.TryParse(Principal!.FindFirstValue("sid"), out var id) ? id : null;

    public string? UserAgent
    {
        get
        {
            var value = _accessor.HttpContext?.Request.Headers.UserAgent.ToString();
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }
    }

    public IReadOnlyCollection<string> Roles
        => Principal?.FindAll("role").Select(c => c.Value).ToArray() ?? [];

    public string? IpAddress => ClientAddress.From(_accessor.HttpContext);
}

internal static class ClientAddress
{
    public static string? From(HttpContext? context)
    {
        var address = context?.Connection.RemoteIpAddress;
        if (address is null)
        {
            return null;
        }

        return (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString();
    }
}
