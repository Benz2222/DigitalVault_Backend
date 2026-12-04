using DigitalVault.BLL.Exceptions;
using FluentValidation;
using Microsoft.AspNetCore.Mvc.Filters;
using ValidationException = DigitalVault.BLL.Exceptions.ValidationException;

namespace DigitalVault.API.Filters;

/// <summary>
/// Runs the FluentValidation validator registered for every action argument and raises the application
/// <see cref="ValidationException"/>, which the global handler turns into a 400 ValidationProblemDetails.
/// </summary>
public sealed class ValidationFilter : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var errors = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        foreach (var argument in context.ActionArguments.Values)
        {
            if (argument is null)
            {
                continue;
            }

            AddNulErrors(argument, errors);

            var validatorType = typeof(IValidator<>).MakeGenericType(argument.GetType());
            if (context.HttpContext.RequestServices.GetService(validatorType) is not IValidator validator)
            {
                continue;
            }

            var result = await validator.ValidateAsync(new ValidationContext<object>(argument), context.HttpContext.RequestAborted);
            foreach (var failure in result.Errors)
            {
                var key = ToCamelCase(failure.PropertyName);
                if (!errors.TryGetValue(key, out var list))
                {
                    errors[key] = list = [];
                }

                list.Add(failure.ErrorMessage);
            }
        }

        if (errors.Count > 0)
        {
            throw new ValidationException("One or more validation errors occurred.",
                errors.ToDictionary(e => e.Key, e => e.Value.Distinct().ToArray()));
        }

        await next();
    }

    /// <summary>
    /// A NUL character is valid JSON but cannot be stored (PostgreSQL rejects it, which would surface as a 500), so it is a 400
    /// for every string of every request body.
    /// </summary>
    private static void AddNulErrors(object argument, Dictionary<string, List<string>> errors)
    {
        if (argument is string or ValueType)
        {
            return;
        }

        foreach (var property in argument.GetType().GetProperties())
        {
            if (property.PropertyType == typeof(string) && property.GetIndexParameters().Length == 0
                && property.GetValue(argument) is string text && text.Contains('\0'))
            {
                var key = ToCamelCase(property.Name);
                if (!errors.TryGetValue(key, out var list))
                {
                    errors[key] = list = [];
                }

                list.Add("The value contains characters that are not allowed.");
            }
        }
    }

    private static string ToCamelCase(string name)
        => string.IsNullOrEmpty(name) ? name : char.ToLowerInvariant(name[0]) + name[1..];
}

internal static class RequestModelValidator
{
    public static async Task ValidateAsync<T>(HttpContext httpContext, T model, CancellationToken ct)
        where T : class
    {
        var errors = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        foreach (var property in typeof(T).GetProperties())
        {
            if (property.PropertyType == typeof(string) && property.GetIndexParameters().Length == 0
                && property.GetValue(model) is string text && text.Contains('\0'))
            {
                var key = ToCamelCase(property.Name);
                if (!errors.TryGetValue(key, out var list))
                {
                    errors[key] = list = [];
                }

                list.Add("The value contains characters that are not allowed.");
            }
        }

        if (httpContext.RequestServices.GetService(typeof(IValidator<T>)) is IValidator<T> validator)
        {
            var result = await validator.ValidateAsync(model, ct);
            foreach (var failure in result.Errors)
            {
                var key = string.IsNullOrEmpty(failure.PropertyName)
                    ? "request"
                    : ToCamelCase(failure.PropertyName);
                if (!errors.TryGetValue(key, out var list))
                {
                    errors[key] = list = [];
                }

                list.Add(failure.ErrorMessage);
            }
        }

        if (errors.Count > 0)
        {
            throw new ValidationException(
                "One or more validation errors occurred.",
                errors.ToDictionary(e => e.Key, e => e.Value.Distinct().ToArray()));
        }
    }

    private static string ToCamelCase(string name)
        => string.IsNullOrEmpty(name) ? name : char.ToLowerInvariant(name[0]) + name[1..];
}
