using System.Diagnostics;
using DigitalVault.BLL.Exceptions;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace DigitalVault.API.ExceptionHandling;

/// <summary>Maps application exceptions to RFC 7807 ProblemDetails; unexpected errors never leak details.</summary>
public sealed class GlobalExceptionHandler : IExceptionHandler
{
    private readonly IProblemDetailsService _problemDetails;
    private readonly ILogger<GlobalExceptionHandler> _logger;
    private readonly IHostEnvironment _environment;

    public GlobalExceptionHandler(
        IProblemDetailsService problemDetails,
        ILogger<GlobalExceptionHandler> logger,
        IHostEnvironment environment)
    {
        _problemDetails = problemDetails;
        _logger = logger;
        _environment = environment;
    }

    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        var traceId = Activity.Current?.Id ?? httpContext.TraceIdentifier;

        ProblemDetails problem;
        switch (exception)
        {
            case ValidationException v:
                problem = new ValidationProblemDetails(v.Errors.ToDictionary(e => e.Key, e => e.Value))
                {
                    Status = StatusCodes.Status400BadRequest,
                    Title = "One or more validation errors occurred.",
                    Detail = v.Message
                };
                break;
            case AuthenticationFailedException e:
                httpContext.Response.Headers.WWWAuthenticate = "Bearer";
                problem = Create(StatusCodes.Status401Unauthorized, "Unauthorized", e.Message);
                break;
            case ForbiddenException e:
                problem = Create(StatusCodes.Status403Forbidden, "Forbidden", e.Message);
                break;
            case NotFoundException e:
                problem = Create(StatusCodes.Status404NotFound, "Not Found", e.Message);
                break;
            case ConflictException e:
                problem = Create(StatusCodes.Status409Conflict, "Conflict", e.Message);
                break;
            case BusinessRuleException e:
                problem = Create(StatusCodes.Status422UnprocessableEntity, "Business rule violation", e.Message);
                break;
            case PayloadTooLargeException e:
                problem = Create(StatusCodes.Status413PayloadTooLarge, "Payload Too Large", e.Message);
                break;
            case UnsupportedMediaTypeException e:
                problem = Create(StatusCodes.Status415UnsupportedMediaType, "Unsupported Media Type", e.Message);
                break;
            case ServiceUnavailableException e:
                problem = Create(StatusCodes.Status503ServiceUnavailable, "Service Unavailable", e.Message);
                break;
            case BadHttpRequestException b:
                _logger.LogWarning("Bad HTTP request with status {StatusCode}. TraceId {TraceId}", b.StatusCode, traceId);
                problem = Create(b.StatusCode, TitleFor(b.StatusCode), null);
                break;
            default:
                LogUnexpected(exception, traceId);
                problem = Create(StatusCodes.Status500InternalServerError, "An unexpected error occurred.", null);
                break;
        }

        problem.Extensions["traceId"] = traceId;
        if (exception is AppException app)
        {
            problem.Extensions["code"] = app.Code;
        }

        httpContext.Response.StatusCode = problem.Status!.Value;
        var written = await _problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = problem
        });

        if (!written)
        {
            await httpContext.Response.WriteAsJsonAsync(problem, options: null, contentType: "application/problem+json", cancellationToken);
        }

        return true;
    }

    private void LogUnexpected(Exception exception, string traceId)
    {
        if (_environment.IsDevelopment())
        {
            _logger.LogError(exception, "Unhandled exception. TraceId {TraceId}", traceId);
            return;
        }

        // Exception messages can contain PII (e.g. SQL values): log only type names and the database error code (SQLSTATE).
        var innermost = exception;
        string? sqlState = null;
        for (var current = exception; current is not null; current = current.InnerException)
        {
            innermost = current;
            if (sqlState is null && current.GetType().FullName == "Npgsql.PostgresException"
                && current.GetType().GetProperty("SqlState")?.GetValue(current) is string state)
            {
                sqlState = state;
            }
        }

        _logger.LogError(
            "Unhandled exception of type {ExceptionType} (innermost {InnermostType}, SQLSTATE {SqlState}). TraceId {TraceId}",
            exception.GetType().FullName, innermost.GetType().FullName, sqlState, traceId);
    }

    private static string TitleFor(int status) => status switch
    {
        StatusCodes.Status400BadRequest => "Bad Request",
        StatusCodes.Status408RequestTimeout => "Request Timeout",
        StatusCodes.Status413PayloadTooLarge => "Payload Too Large",
        _ => "Request Error"
    };

    private static ProblemDetails Create(int status, string title, string? detail)
        => new() { Status = status, Title = title, Detail = detail };
}
