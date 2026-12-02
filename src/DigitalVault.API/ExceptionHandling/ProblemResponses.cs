using System.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace DigitalVault.API.ExceptionHandling;

/// <summary>Writes ProblemDetails responses outside MVC (JWT challenge, rate limiter).</summary>
internal static class ProblemResponses
{
    public static async Task WriteAsync(HttpContext context, int status, string title, string code, CancellationToken ct = default)
    {
        var problem = new ProblemDetails { Status = status, Title = title };
        problem.Extensions["code"] = code;
        problem.Extensions["traceId"] = Activity.Current?.Id ?? context.TraceIdentifier;

        context.Response.StatusCode = status;
        var service = context.RequestServices.GetRequiredService<IProblemDetailsService>();
        var written = await service.TryWriteAsync(new ProblemDetailsContext { HttpContext = context, ProblemDetails = problem });
        if (!written)
        {
            await context.Response.WriteAsJsonAsync(problem, options: null, contentType: "application/problem+json", ct);
        }
    }
}
