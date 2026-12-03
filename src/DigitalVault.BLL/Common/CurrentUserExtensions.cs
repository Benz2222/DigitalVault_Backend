using DigitalVault.BLL.Exceptions;

namespace DigitalVault.BLL.Common;

internal static class CurrentUserExtensions
{
    /// <summary>The caller's user id from the token; the actor is never taken from a request body, query or route.</summary>
    public static int RequireUserId(this ICurrentUser currentUser)
        => currentUser.UserId ?? throw new AuthenticationFailedException("Authentication is required.", "UNAUTHENTICATED");
}
