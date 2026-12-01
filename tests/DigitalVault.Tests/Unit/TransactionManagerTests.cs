using System.Data;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Services.Common;
using DigitalVault.DAL.Exceptions;
using DigitalVault.DAL.Transactions;

namespace DigitalVault.Tests.Unit;

public sealed class TransactionManagerTests
{
    private sealed class FakeUnitOfWork : IUnitOfWork
    {
        public Exception? ToThrow { get; set; }
        public bool HasActiveTransaction { get; set; }
        public IsolationLevel? LastIsolation { get; private set; }
        public int SaveResult { get; set; } = 7;

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
            => ToThrow is null ? Task.FromResult(SaveResult) : Task.FromException<int>(ToThrow);

        public Task ExecuteInTransactionAsync(Func<CancellationToken, Task> operation,
            IsolationLevel isolationLevel = IsolationLevel.ReadCommitted, CancellationToken cancellationToken = default)
        {
            LastIsolation = isolationLevel;
            return ToThrow is null ? operation(cancellationToken) : Task.FromException(ToThrow);
        }

        public Task<TResult> ExecuteInTransactionAsync<TResult>(Func<CancellationToken, Task<TResult>> operation,
            IsolationLevel isolationLevel = IsolationLevel.ReadCommitted, CancellationToken cancellationToken = default)
        {
            LastIsolation = isolationLevel;
            return ToThrow is null ? operation(cancellationToken) : Task.FromException<TResult>(ToThrow);
        }
    }

    [Fact]
    public async Task Given_DataConcurrencyException_When_Execute_Then_ConflictConcurrencyWithInner()
    {
        var inner = new DataConcurrencyException();
        var sut = new TransactionManager(new FakeUnitOfWork { ToThrow = inner });

        var ex = await Assert.ThrowsAsync<ConflictException>(() => sut.ExecuteAsync(_ => Task.CompletedTask));

        Assert.Equal("CONCURRENCY_CONFLICT", ex.Code);
        Assert.Same(inner, ex.InnerException);
    }

    [Fact]
    public async Task Given_DataConflictException_When_ExecuteWithResult_Then_ConflictDuplicateWithInner()
    {
        var inner = new DataConflictException();
        var sut = new TransactionManager(new FakeUnitOfWork { ToThrow = inner });

        var ex = await Assert.ThrowsAsync<ConflictException>(() => sut.ExecuteAsync(_ => Task.FromResult(1)));

        Assert.Equal("DUPLICATE_DATA", ex.Code);
        Assert.Same(inner, ex.InnerException);
    }

    [Fact]
    public async Task Given_DataExceptions_When_SaveChanges_Then_MappedToConflict()
    {
        var sut1 = new TransactionManager(new FakeUnitOfWork { ToThrow = new DataConcurrencyException() });
        var sut2 = new TransactionManager(new FakeUnitOfWork { ToThrow = new DataConflictException() });

        Assert.Equal("CONCURRENCY_CONFLICT", (await Assert.ThrowsAsync<ConflictException>(() => sut1.SaveChangesAsync())).Code);
        Assert.Equal("DUPLICATE_DATA", (await Assert.ThrowsAsync<ConflictException>(() => sut2.SaveChangesAsync())).Code);
    }

    [Fact]
    public async Task Given_OtherDataAccessException_When_Execute_Then_DataStoreExceptionWithInner()
    {
        var original = new DataAccessException("boom with SQL details");
        var sut = new TransactionManager(new FakeUnitOfWork { ToThrow = original });

        var ex = await Assert.ThrowsAsync<DataStoreException>(() => sut.ExecuteAsync(_ => Task.CompletedTask));

        Assert.Equal("DATA_STORE_ERROR", ex.Code);
        Assert.Same(original, ex.InnerException);
        Assert.DoesNotContain("SQL details", ex.Message);
    }

    [Fact]
    public async Task Given_OtherDataAccessException_When_SaveChangesOrResultExecute_Then_DataStoreException()
    {
        var sut = new TransactionManager(new FakeUnitOfWork { ToThrow = new DataAccessException("x") });

        Assert.Equal("DATA_STORE_ERROR", (await Assert.ThrowsAsync<DataStoreException>(() => sut.SaveChangesAsync())).Code);
        Assert.Equal("DATA_STORE_ERROR", (await Assert.ThrowsAsync<DataStoreException>(() => sut.ExecuteAsync(_ => Task.FromResult(1)))).Code);
    }

    [Fact]
    public async Task Given_NonDataException_When_Execute_Then_PassedThroughUnchanged()
    {
        var original = new InvalidOperationException("nope");
        var sut = new TransactionManager(new FakeUnitOfWork { ToThrow = original });

        Assert.Same(original, await Assert.ThrowsAsync<InvalidOperationException>(() => sut.ExecuteAsync(_ => Task.CompletedTask)));
    }

    [Fact]
    public async Task Given_AppException_When_Execute_Then_PassedThroughUnchanged()
    {
        var original = new BusinessRuleException("rule");
        var sut = new TransactionManager(new FakeUnitOfWork { ToThrow = original });

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() => sut.ExecuteAsync(_ => Task.CompletedTask));

        Assert.Same(original, ex);
    }

    [Fact]
    public async Task Given_IsolationLevel_When_Execute_Then_ForwardedToUnitOfWork()
    {
        var uow = new FakeUnitOfWork();
        var sut = new TransactionManager(uow);

        await sut.ExecuteAsync(_ => Task.CompletedTask, IsolationLevel.Serializable);
        Assert.Equal(IsolationLevel.Serializable, uow.LastIsolation);

        await sut.ExecuteAsync(_ => Task.FromResult(1), IsolationLevel.RepeatableRead);
        Assert.Equal(IsolationLevel.RepeatableRead, uow.LastIsolation);

        await sut.ExecuteAsync(_ => Task.CompletedTask);
        Assert.Equal(IsolationLevel.ReadCommitted, uow.LastIsolation);
    }

    [Fact]
    public void Given_UnitOfWorkState_When_ReadHasActiveTransaction_Then_Forwarded()
    {
        var uow = new FakeUnitOfWork();
        var sut = new TransactionManager(uow);

        Assert.False(sut.HasActiveTransaction);
        uow.HasActiveTransaction = true;
        Assert.True(sut.HasActiveTransaction);
    }

    [Fact]
    public async Task Given_Success_When_SaveChangesAndExecuteResult_Then_ReturnsValues()
    {
        var sut = new TransactionManager(new FakeUnitOfWork { SaveResult = 3 });

        Assert.Equal(3, await sut.SaveChangesAsync());
        Assert.Equal("x", await sut.ExecuteAsync(_ => Task.FromResult("x")));
    }

    [Fact]
    public async Task Given_NullOperation_When_Execute_Then_ArgumentNullException()
    {
        var sut = new TransactionManager(new FakeUnitOfWork());

        await Assert.ThrowsAsync<ArgumentNullException>(() => sut.ExecuteAsync((Func<CancellationToken, Task>)null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => sut.ExecuteAsync((Func<CancellationToken, Task<int>>)null!));
    }
}
