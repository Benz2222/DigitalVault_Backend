namespace DigitalVault.API.Swagger;

/// <summary>Error body of every failed request (<c>application/problem+json</c>, RFC 7807). Documentation-only type: it is never instantiated.</summary>
public sealed class ProblemResponse
{
    /// <summary>URI reference identifying the problem type (informational).</summary>
    public string? Type { get; set; }

    /// <summary>Short, human-readable summary of the problem type.</summary>
    public string? Title { get; set; }

    /// <summary>HTTP status code.</summary>
    public int Status { get; set; }

    /// <summary>Human-readable explanation. Absent for unexpected (500) errors.</summary>
    public string? Detail { get; set; }

    /// <summary>Correlation id of the request; quote it when reporting a problem.</summary>
    public string? TraceId { get; set; }

    /// <summary>Stable machine-readable error code (for example INVALID_CREDENTIALS). Branch on this, not on the message.</summary>
    public string? Code { get; set; }

    /// <summary>Only for validation errors (400): field name to the list of messages.</summary>
    public Dictionary<string, string[]>? Errors { get; set; }
}
