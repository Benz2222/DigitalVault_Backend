namespace DigitalVault.BLL.Exceptions;

/// <summary>Base class for application (business) exceptions mapped to ProblemDetails by the API.</summary>
public abstract class AppException : Exception
{
    protected AppException(string message, string code, Exception? innerException = null)
        : base(message, innerException)
    {
        Code = code;
    }

    /// <summary>Stable machine-readable error code.</summary>
    public string Code { get; }
}

public sealed class ValidationException : AppException
{
    public ValidationException(string message, IReadOnlyDictionary<string, string[]>? errors = null,
        string code = "VALIDATION_FAILED", Exception? innerException = null)
        : base(message, code, innerException)
    {
        Errors = errors ?? new Dictionary<string, string[]>();
    }

    /// <summary>Field name to error messages.</summary>
    public IReadOnlyDictionary<string, string[]> Errors { get; }
}

public sealed class NotFoundException : AppException
{
    public NotFoundException(string message = "The requested resource was not found.",
        string code = "NOT_FOUND", Exception? innerException = null)
        : base(message, code, innerException) { }
}

public sealed class ForbiddenException : AppException
{
    public ForbiddenException(string message = "You are not allowed to perform this action.",
        string code = "FORBIDDEN", Exception? innerException = null)
        : base(message, code, innerException) { }
}

public sealed class ConflictException : AppException
{
    public ConflictException(string message = "The request conflicts with the current state of the resource.",
        string code = "CONFLICT", Exception? innerException = null)
        : base(message, code, innerException) { }
}

public sealed class BusinessRuleException : AppException
{
    public BusinessRuleException(string message,
        string code = "BUSINESS_RULE_VIOLATION", Exception? innerException = null)
        : base(message, code, innerException) { }
}

/// <summary>Unexpected data store failure; the API returns a generic 500 without internal details.</summary>
public sealed class DataStoreException : AppException
{
    public DataStoreException(Exception? innerException = null)
        : base("A data store error occurred.", "DATA_STORE_ERROR", innerException) { }
}

/// <summary>A dependency or feature is not available (for example Google sign-in is not configured); the API answers 503.</summary>
public sealed class ServiceUnavailableException : AppException
{
    public ServiceUnavailableException(string message, string code, Exception? innerException = null)
        : base(message, code, innerException) { }
}

/// <summary>Uploaded payload exceeds the configured maximum size; the API answers 413.</summary>
public sealed class PayloadTooLargeException : AppException
{
    public PayloadTooLargeException(string message = "The uploaded file exceeds the maximum allowed size.",
        string code = "FILE_TOO_LARGE", Exception? innerException = null)
        : base(message, code, innerException) { }
}

/// <summary>Uploaded file format or MIME type is not allowed; the API answers 415.</summary>
public sealed class UnsupportedMediaTypeException : AppException
{
    public UnsupportedMediaTypeException(string message = "The uploaded file type is not supported.",
        string code = "UNSUPPORTED_MEDIA_TYPE", Exception? innerException = null)
        : base(message, code, innerException) { }
}
