using DigitalVault.BLL.Exceptions;
using Microsoft.AspNetCore.Mvc.Filters;

namespace DigitalVault.API.Filters;

/// <summary>
/// Answers 413 before model binding when the declared Content-Length is too big. Without it, MVC form binding swallows the
/// server's size error and reports a generic 400. Bodies without a Content-Length are still cut by the request size limit.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class MaxContentLengthAttribute : Attribute, IResourceFilter
{
    private readonly long _maxBytes;

    public MaxContentLengthAttribute(long maxBytes)
    {
        _maxBytes = maxBytes;
    }

    public void OnResourceExecuting(ResourceExecutingContext context)
    {
        if (context.HttpContext.Request.ContentLength > _maxBytes)
        {
            throw new PayloadTooLargeException("The uploaded file is too large.");
        }
    }

    public void OnResourceExecuted(ResourceExecutedContext context)
    {
    }
}
