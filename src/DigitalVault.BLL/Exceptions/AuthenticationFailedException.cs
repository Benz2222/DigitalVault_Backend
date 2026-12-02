namespace DigitalVault.BLL.Exceptions;

/// <summary>Credentials or token rejected; the API maps it to 401 with a stable <c>code</c>.</summary>
public sealed class AuthenticationFailedException : AppException
{
    public AuthenticationFailedException(string message, string code, Exception? innerException = null)
        : base(message, code, innerException) { }
}
