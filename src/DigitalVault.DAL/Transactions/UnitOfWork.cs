using System.Data;
using DigitalVault.DAL.Context;
using DigitalVault.DAL.Exceptions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace DigitalVault.DAL.Transactions;

/// <summary>
/// <see cref="IUnitOfWork"/> over the scoped <see cref="AppDbContext"/>.
/// While a transaction is active, raw EF/SQL exceptions always propagate untranslated so the outermost
/// execution strategy can detect transient errors (e.g. deadlock 1205) and retry the whole operation.
/// Translation to Data Access exceptions happens only when no transaction is active, or at the outermost
/// ExecuteInTransactionAsync after the strategy has finished.
/// After a failed transaction the change tracker is reset.
/// </summary>
public sealed class UnitOfWork : IUnitOfWork
{
    private const int SqlUniqueIndexViolation = 2601;
    private const int SqlUniqueConstraintViolation = 2627;

    private readonly AppDbContext _context;

    public UnitOfWork(AppDbContext context)
    {
        _context = context;
    }

    public bool HasActiveTransaction => _context.Database.CurrentTransaction is not null;

    public async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        if (_context.Database.CurrentTransaction is not null)
        {
            // Never translate inside a transaction: the outer execution strategy must see the raw exception.
            return await _context.SaveChangesAsync(cancellationToken);
        }

        try
        {
            return await _context.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex) when (Translate(ex) is { } translated)
        {
            throw translated;
        }
    }

    public Task ExecuteInTransactionAsync(
        Func<CancellationToken, Task> operation,
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        return ExecuteInTransactionAsync<bool>(
            async ct =>
            {
                await operation(ct);
                return true;
            },
            isolationLevel,
            cancellationToken);
    }

    /// <remarks>
    /// If the commit itself fails with a transient error, the server may already have committed; the retry may
    /// run the operation again. Critical writes must rely on unique constraints/idempotency keys.
    /// </remarks>
    public async Task<TResult> ExecuteInTransactionAsync<TResult>(
        Func<CancellationToken, Task<TResult>> operation,
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);

        // Join the ambient transaction: no new transaction, no commit. Raw exceptions propagate to the outermost scope.
        if (_context.Database.CurrentTransaction is { } current)
        {
            var currentLevel = current.GetDbTransaction().IsolationLevel;
            if (Rank(isolationLevel) > Rank(currentLevel))
            {
                throw new InvalidOperationException(
                    $"A nested transaction cannot raise the isolation level from {currentLevel} to {isolationLevel}; " +
                    "start the outermost transaction with the strictest level required.");
            }

            var joined = await operation(cancellationToken);
            await _context.SaveChangesAsync(cancellationToken);
            return joined;
        }

        var strategy = _context.Database.CreateExecutionStrategy();
        var attempt = 0;

        try
        {
            return await strategy.ExecuteAsync(async ct =>
            {
                if (attempt++ > 0)
                {
                    _context.ChangeTracker.Clear();
                }

                await using var tx = await _context.Database.BeginTransactionAsync(isolationLevel, ct);
                try
                {
                    var result = await operation(ct);
                    await _context.SaveChangesAsync(acceptAllChangesOnSuccess: false, ct);
                    await tx.CommitAsync(ct);
                    _context.ChangeTracker.AcceptAllChanges();
                    return result;
                }
                catch
                {
                    await TryRollbackAsync(tx);
                    throw;
                }
            }, cancellationToken);
        }
        catch (Exception ex)
        {
            _context.ChangeTracker.Clear();
            if (Translate(ex) is { } translated)
            {
                throw translated;
            }

            throw;
        }
    }

    private static int Rank(IsolationLevel level) => level switch
    {
        IsolationLevel.ReadUncommitted => 0,
        // Snapshot shares rank 2 with RepeatableRead although semantics differ; Snapshot is not used by the design.
        IsolationLevel.RepeatableRead or IsolationLevel.Snapshot => 2,
        IsolationLevel.Serializable => 3,
        _ => 1 // ReadCommitted, Unspecified, Chaos
    };

    private static async Task TryRollbackAsync(IDbContextTransaction tx)
    {
        try
        {
            await tx.RollbackAsync(CancellationToken.None);
        }
        catch
        {
            // A rollback failure must not hide the original exception.
        }
    }

    /// <summary>Maps EF/SQL exceptions to Data Access exceptions; returns null for exceptions that must pass through unchanged.</summary>
    private static Exception? Translate(Exception ex)
    {
        switch (ex)
        {
            case DbUpdateConcurrencyException:
                return new DataConcurrencyException(ex);
            case DbUpdateException:
                return IsUniqueViolation(ex) ? new DataConflictException(ex) : new DataAccessException("The database update failed.", ex);
            case RetryLimitExceededException retry:
                return retry.InnerException is { } inner && Translate(inner) is { } t
                    ? t
                    : new DataAccessException("The database operation failed after the maximum number of retries.", retry);
            default:
                return null;
        }
    }

    private static bool IsUniqueViolation(Exception ex)
    {
        for (var current = ex.InnerException; current is not null; current = current.InnerException)
        {
            if (current is SqlException { Number: SqlUniqueIndexViolation or SqlUniqueConstraintViolation })
            {
                return true;
            }
        }

        return false;
    }
}
