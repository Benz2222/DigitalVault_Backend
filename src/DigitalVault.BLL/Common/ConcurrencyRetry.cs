using DigitalVault.BLL.Exceptions;

namespace DigitalVault.BLL.Common;

/// <summary>Bounded retry of an operation that lost an optimistic-concurrency race.</summary>
internal static class ConcurrencyRetry
{
    public const string ConflictCode = "CONCURRENCY_CONFLICT";

    public static bool IsConcurrencyConflict(ConflictException ex) => ex.Code == ConflictCode;

    /// <summary>Runs <paramref name="operation"/> (given the zero-based attempt number) up to <paramref name="maxAttempts"/> times.</summary>
    public static async Task<T> RunAsync<T>(int maxAttempts, Func<int, Task<T>> operation)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await operation(attempt);
            }
            catch (ConflictException ex) when (IsConcurrencyConflict(ex) && attempt + 1 < maxAttempts)
            {
                // Lost a race: the transaction manager already reset the change tracker, so a re-run reloads fresh data.
            }
        }
    }
}
