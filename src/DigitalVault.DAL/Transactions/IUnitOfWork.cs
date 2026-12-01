using System.Data;

namespace DigitalVault.DAL.Transactions;

/// <summary>
/// Unit of Work over the scoped <c>AppDbContext</c>. All repositories of one request share the same
/// context, so one <see cref="SaveChangesAsync"/> or one transactional operation commits their changes together.
/// </summary>
/// <remarks>
/// Error contract (all implementations): a failed save never leaks EF Core / database provider exceptions.
/// <list type="bullet">
/// <item><see cref="Exceptions.DataConcurrencyException"/> — optimistic concurrency (concurrency stamp) conflict.</item>
/// <item><see cref="Exceptions.DataConflictException"/> — unique index / primary key violation.</item>
/// <item><see cref="Exceptions.DataAccessException"/> — any other database update failure.</item>
/// </list>
/// </remarks>
public interface IUnitOfWork
{
    /// <summary>True while an explicit transaction started by <see cref="ExecuteInTransactionAsync"/> is open.</summary>
    bool HasActiveTransaction { get; }

    /// <summary>Persists tracked changes. Inside a transaction the changes are not committed until the transaction completes.</summary>
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs <paramref name="operation"/> inside a database transaction with the given isolation level, then saves
    /// tracked changes and commits. Any exception rolls the transaction back and is rethrown (translated per the
    /// error contract). Transient failures (e.g. deadlock) are retried by the execution strategy: the whole
    /// operation is re-run on a cleared change tracker, so it must load the data it needs itself and must not
    /// have external side effects (send email after commit instead).
    /// If a transaction is already active, the operation joins it (no nested transaction is created). Joining with an
    /// equal or weaker isolation level is allowed; requesting a stricter level than the active transaction's
    /// throws <see cref="InvalidOperationException"/> (start the outermost transaction with the strictest level needed).
    /// Inside a transaction, exceptions are not translated; they propagate raw to the outermost call, which translates them.
    /// After a failed transaction the change tracker is reset.
    /// If the commit itself fails with a transient error, the server may already have committed; the retry may
    /// run the operation again. Critical writes must rely on unique constraints/idempotency keys.
    /// </summary>
    Task ExecuteInTransactionAsync(
        Func<CancellationToken, Task> operation,
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        CancellationToken cancellationToken = default);

    /// <inheritdoc cref="ExecuteInTransactionAsync(Func{CancellationToken, Task}, IsolationLevel, CancellationToken)"/>
    Task<TResult> ExecuteInTransactionAsync<TResult>(
        Func<CancellationToken, Task<TResult>> operation,
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        CancellationToken cancellationToken = default);
}
