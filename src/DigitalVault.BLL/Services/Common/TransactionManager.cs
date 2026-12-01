using System.Data;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Interfaces;
using DigitalVault.DAL.Exceptions;
using DigitalVault.DAL.Transactions;

namespace DigitalVault.BLL.Services.Common;

/// <inheritdoc cref="ITransactionManager"/>
public sealed class TransactionManager : ITransactionManager
{
    private readonly IUnitOfWork _unitOfWork;

    public TransactionManager(IUnitOfWork unitOfWork)
    {
        _unitOfWork = unitOfWork;
    }

    public bool HasActiveTransaction => _unitOfWork.HasActiveTransaction;

    public Task<int> SaveChangesAsync(CancellationToken ct = default)
        => RunAsync(() => _unitOfWork.SaveChangesAsync(ct));

    public Task ExecuteAsync(Func<CancellationToken, Task> operation,
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        return RunAsync(async () =>
        {
            await _unitOfWork.ExecuteInTransactionAsync(operation, isolationLevel, ct);
            return 0;
        });
    }

    public Task<TResult> ExecuteAsync<TResult>(Func<CancellationToken, Task<TResult>> operation,
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        return RunAsync(() => _unitOfWork.ExecuteInTransactionAsync(operation, isolationLevel, ct));
    }

    private static async Task<T> RunAsync<T>(Func<Task<T>> action)
    {
        try
        {
            return await action();
        }
        catch (DataConcurrencyException ex)
        {
            throw new ConflictException("The data was modified by another user. Reload and try again.",
                "CONCURRENCY_CONFLICT", ex);
        }
        catch (DataConflictException ex)
        {
            throw new ConflictException("The data conflicts with an existing record.", "DUPLICATE_DATA", ex);
        }
        catch (DataAccessException ex)
        {
            throw new DataStoreException(ex);
        }
    }
}
