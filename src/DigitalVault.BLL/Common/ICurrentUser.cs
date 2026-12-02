namespace DigitalVault.BLL.Common;

/// <summary>The authenticated caller, derived by the API from the validated JWT only (never from request bodies).</summary>
public interface ICurrentUser
{
    bool IsAuthenticated { get; }

    /// <summary>User id from the <c>sub</c> claim; null when not authenticated.</summary>
    int? UserId { get; }

    /// <summary>Session id (refresh-token family) from the <c>sid</c> claim; null when absent or not authenticated.</summary>
    Guid? SessionId { get; }

    /// <summary>Role names from the current (database-verified) principal.</summary>
    IReadOnlyCollection<string> Roles { get; }

    /// <summary>Client IP address: the connection address, or the edge-proxy header configured in ReverseProxy:ClientIpHeader (X-Forwarded-For is not trusted); null when unknown.</summary>
    string? IpAddress { get; }

    /// <summary>Raw User-Agent request header (informational only); null when absent.</summary>
    string? UserAgent { get; }
}
