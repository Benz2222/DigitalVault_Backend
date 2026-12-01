using System.Data;

namespace DigitalVault.BLL.Interfaces;

/// <summary>
/// BLL entry point for persistence and transactions. Translates data-access failures into application exceptions
/// so that upper layers never see DAL exception types.
/// </summary>
/// <remarks>
/// Rules for <c>ExecuteAsync</c> operations: the operation must be re-runnable (transient failures may re-run it
/// on a cleared change tracker), so it must load the data it needs itself and must not perform external side
/// effects (emails, HTTP calls); do those after the call returns. When a transaction is already active the
/// operation joins it; a stricter isolation level than the active transaction's throws
/// <see cref="InvalidOperationException"/>, an equal or weaker one is accepted. After a failed transaction the change
/// tracker is reset. If the commit itself fails transiently the server may already have committed and the retry may
/// run the operation again, so critical writes must rely on unique constraints/idempotency keys.
/// </remarks>
public interface ITransactionManager
{
    /// <summary>True while an explicit transaction is open.</summary>
    bool HasActiveTransaction { get; }

    /// <summary>Persists tracked changes (not committed until the transaction completes if one is active).</summary>
    /// <remarks>
    /// Translation to <see cref="Exceptions.ConflictException"/> happens only when no transaction is active. Inside
    /// <see cref="ExecuteAsync(Func{CancellationToken, Task}, System.Data.IsolationLevel, CancellationToken)"/> the raw
    /// exception propagates so the outermost call can retry/translate: do not catch-and-recover inside an operation
    /// (check existence first instead). After a failed save the caller must not continue with the same changes.
    /// </remarks>
    /// <exception cref="Exceptions.ConflictException">Concurrency conflict (CONCURRENCY_CONFLICT) or duplicate data (DUPLICATE_DATA), when no transaction is active.</exception>
    Task<int> SaveChangesAsync(CancellationToken ct = default);

    /// <summary>Runs the operation in a transaction, saves and commits.</summary>
    Task ExecuteAsync(Func<CancellationToken, Task> operation,
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted, CancellationToken ct = default);

    /// <summary>Runs the operation in a transaction, saves and commits, returning the operation result.</summary>
    Task<TResult> ExecuteAsync<TResult>(Func<CancellationToken, Task<TResult>> operation,
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted, CancellationToken ct = default);
}
