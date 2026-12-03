using DigitalVault.API.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace DigitalVault.API.Swagger;

/// <summary>
/// Documents what the pipeline really does for every operation: the Bearer requirement, the success status and the
/// problem+json errors (common ones derived from the endpoint, business codes from <see cref="ErrorCatalog"/>).
/// Metadata only; it never changes behaviour.
/// </summary>
public sealed class ApiDocsOperationFilter : IOperationFilter
{
    private const string ProblemContentType = "application/problem+json";

    private static readonly Dictionary<int, string> Titles = new()
    {
        [400] = "Bad Request", [401] = "Unauthorized", [403] = "Forbidden", [404] = "Not Found", [409] = "Conflict",
        [413] = "Payload Too Large", [415] = "Unsupported Media Type", [422] = "Business rule violation",
        [429] = "Too Many Requests", [500] = "Internal Server Error", [503] = "Service Unavailable",
    };

    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        if (context.ApiDescription.ActionDescriptor is not ControllerActionDescriptor action)
        {
            return;
        }

        var metadata = action.EndpointMetadata;
        var authorize = metadata.OfType<IAuthorizeData>().ToList();
        var needsAuth = authorize.Count > 0 && !metadata.OfType<IAllowAnonymous>().Any();
        var key = $"{action.ControllerName}.{action.ActionName}";
        ErrorCatalog.Endpoints.TryGetValue(key, out var doc);

        if (needsAuth)
        {
            operation.Security = [new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference("Bearer", context.Document)] = [] }];
        }

        var codes = new SortedDictionary<int, List<string>>();
        void Add(int status, params string[] values)
        {
            if (!codes.TryGetValue(status, out var list))
            {
                codes[status] = list = [];
            }

            list.AddRange(values.Where(v => !list.Contains(v)));
        }

        var hasInput = operation.RequestBody is not null
            || operation.Parameters?.Any(p => p.In is ParameterLocation.Query) == true;
        if (hasInput) Add(400, "VALIDATION_FAILED");
        if (needsAuth) Add(401, "UNAUTHENTICATED");
        if (authorize.Any(a => !string.IsNullOrEmpty(a.Policy) || !string.IsNullOrEmpty(a.Roles))) Add(403, "FORBIDDEN");
        if (operation.Parameters?.Any(p => p.In is ParameterLocation.Path) == true) Add(404, "NOT_FOUND");
        var rateLimited = metadata.OfType<EnableRateLimitingAttribute>().Any();
        if (rateLimited) Add(429, "RATE_LIMITED");
        foreach (var (status, values) in doc?.Errors ?? new Dictionary<int, string[]>())
        {
            Add(status, values);
        }

        Add(500, "DATA_STORE_ERROR");

        operation.Responses ??= [];
        ApplySuccess(operation, doc);

        var problem = context.SchemaGenerator.GenerateSchema(typeof(ProblemResponse), context.SchemaRepository);
        foreach (var (status, values) in codes)
        {
            var description = status == 500
                ? "Unexpected server error (no code), or DATA_STORE_ERROR. Details are never returned."
                : $"{Titles.GetValueOrDefault(status, "Error")}. code: {string.Join(", ", values)}.";
            var response = new OpenApiResponse
            {
                Description = description,
                Content = new Dictionary<string, IOpenApiMediaType> { [ProblemContentType] = new OpenApiMediaType { Schema = problem } },
            };
            if (status == 429)
            {
                response.Headers = new Dictionary<string, IOpenApiHeader>
                {
                    ["Retry-After"] = new OpenApiHeader
                    {
                        Description = "Seconds to wait before retrying.",
                        Schema = new OpenApiSchema { Type = JsonSchemaType.Integer },
                    },
                };
            }

            operation.Responses[status.ToString(System.Globalization.CultureInfo.InvariantCulture)] = response;
        }
    }

    /// <summary>The action's inferred 200 is moved to the real success status (201/204) so the schema is kept.</summary>
    private static void ApplySuccess(OpenApiOperation operation, EndpointDoc? doc)
    {
        var responses = operation.Responses!;
        if (doc is { Success: 201 or 204 } && responses.Remove("200", out var inferred))
        {
            if (doc.Success == 201 && inferred is OpenApiResponse created)
            {
                created.Description = "Created";
            }

            responses[doc.Success.ToString(System.Globalization.CultureInfo.InvariantCulture)] = doc.Success == 204
                ? new OpenApiResponse { Description = "No Content" }
                : inferred;
        }

        if (doc?.IsFile == true)
        {
            var file = new OpenApiMediaType { Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "binary" } };
            responses["200"] = new OpenApiResponse
            {
                Description = "The decrypted file as an attachment (application/pdf, image/png, image/jpeg or text/plain).",
                Content = new Dictionary<string, IOpenApiMediaType>
                {
                    ["application/pdf"] = file, ["image/png"] = file, ["image/jpeg"] = file, ["text/plain"] = file,
                },
            };
        }
    }
}
