using System.Data;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Services.Common;
using DigitalVault.DAL.Exceptions;
using DigitalVault.Tests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.Tests.Integration;

public sealed class UnitOfWorkTransactionTests : LocalDbTestBase
{
    private const string IsolationSql =
        "SELECT CAST(transaction_isolation_level AS int) AS [Value] FROM sys.dm_exec_sessions WHERE session_id = @@SPID";

    private sealed class MyCustomException : Exception
    {
        public MyCustomException() : base("custom") { }
    }

    private static TestItem NewItem(string name) => new() { Id = Guid.NewGuid(), Name = name };

    private async Task<List<string>> ReadNamesAsync()
    {
        await using var fresh = CreateContext();
        return await fresh.Items.AsNoTracking().Select(i => i.Name).ToListAsync();
    }

    private async Task<Guid> SeedAsync(string name)
    {
        await using var seed = CreateContext();
        var item = NewItem(name);
        seed.Items.Add(item);
        await seed.SaveChangesAsync();
        return item.Id;
    }

    [Fact]
    public async Task Given_Operation_When_ExecuteInTransaction_Then_ChangesCommitted()
    {
        await using var ctx = CreateContext();
        var uow = CreateUnitOfWork(ctx);

        await uow.ExecuteInTransactionAsync(_ =>
        {
            ctx.Items.Add(NewItem("a"));
            return Task.CompletedTask;
        });

        Assert.False(uow.HasActiveTransaction);
        Assert.Equal(["a"], await ReadNamesAsync());
    }

    [Fact]
    public async Task Given_OperationThrows_When_ExecuteInTransaction_Then_RolledBackAndRethrownUnchanged()
    {
        await using var ctx = CreateContext();
        var uow = CreateUnitOfWork(ctx);
        var thrown = new MyCustomException();

        var ex = await Assert.ThrowsAsync<MyCustomException>(() => uow.ExecuteInTransactionAsync(async ct =>
        {
            ctx.Items.Add(NewItem("a"));
            await ctx.SaveChangesAsync(ct); // flushed inside the transaction, must still roll back
            throw thrown;
        }));

        Assert.Same(thrown, ex);
        Assert.False(uow.HasActiveTransaction);
        Assert.Empty(await ReadNamesAsync());
    }

    [Theory]
    [InlineData(IsolationLevel.Serializable, 4)]
    [InlineData(IsolationLevel.ReadCommitted, 2)]
    public async Task Given_IsolationLevel_When_ExecuteInTransaction_Then_LevelAppliedToSession(IsolationLevel level, int expected)
    {
        await using var ctx = CreateContext();
        var uow = CreateUnitOfWork(ctx);

        var actual = await uow.ExecuteInTransactionAsync(
            async ct => (await ctx.Database.SqlQueryRaw<int>(IsolationSql).ToListAsync(ct)).Single(),
            level);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task Given_NoIsolationArgument_When_ExecuteInTransaction_Then_DefaultIsReadCommitted()
    {
        await using var ctx = CreateContext();
        var uow = CreateUnitOfWork(ctx);

        var actual = await uow.ExecuteInTransactionAsync(
            async ct => (await ctx.Database.SqlQueryRaw<int>(IsolationSql).ToListAsync(ct)).Single());

        Assert.Equal(2, actual);
    }

    [Fact]
    public async Task Given_NestedCall_When_OuterThrows_Then_InnerChangesRolledBackToo()
    {
        await using var ctx = CreateContext();
        var uow = CreateUnitOfWork(ctx);
        var activeAfterInner = false;

        await Assert.ThrowsAsync<MyCustomException>(() => uow.ExecuteInTransactionAsync(async ct =>
        {
            await uow.ExecuteInTransactionAsync(_ =>
            {
                ctx.Items.Add(NewItem("inner"));
                return Task.CompletedTask;
            }, IsolationLevel.ReadCommitted, ct);

            activeAfterInner = uow.HasActiveTransaction; // inner must not have committed/closed the outer tx
            throw new MyCustomException();
        }));

        Assert.True(activeAfterInner);
        Assert.False(uow.HasActiveTransaction);
        Assert.Empty(await ReadNamesAsync());
    }

    [Fact]
    public async Task Given_NestedCall_When_OuterSucceeds_Then_BothCommitted()
    {
        await using var ctx = CreateContext();
        var uow = CreateUnitOfWork(ctx);

        await uow.ExecuteInTransactionAsync(async ct =>
        {
            ctx.Items.Add(NewItem("outer"));
            await uow.ExecuteInTransactionAsync(_ =>
            {
                ctx.Items.Add(NewItem("inner"));
                return Task.CompletedTask;
            }, cancellationToken: ct);
        });

        Assert.Equal(["inner", "outer"], (await ReadNamesAsync()).Order().ToList());
    }

    [Fact]
    public async Task Given_DuplicateName_When_SaveChanges_Then_DataConflictException()
    {
        await SeedAsync("dup");
        await using var ctx = CreateContext();
        var uow = CreateUnitOfWork(ctx);
        ctx.Items.Add(NewItem("dup"));

        var ex = await Assert.ThrowsAsync<DataConflictException>(() => uow.SaveChangesAsync());

        Assert.IsAssignableFrom<DbUpdateException>(ex.InnerException);
    }

    [Fact]
    public async Task Given_DuplicateName_When_ExecuteInTransaction_Then_DataConflictExceptionAndRolledBack()
    {
        await SeedAsync("dup");
        await using var ctx = CreateContext();
        var uow = CreateUnitOfWork(ctx);

        await Assert.ThrowsAsync<DataConflictException>(() => uow.ExecuteInTransactionAsync(_ =>
        {
            ctx.Items.Add(NewItem("other"));
            ctx.Items.Add(NewItem("dup"));
            return Task.CompletedTask;
        }));

        Assert.False(uow.HasActiveTransaction);
        Assert.Equal(["dup"], await ReadNamesAsync());
    }

    [Fact]
    public async Task Given_DuplicateName_When_TransactionManagerExecute_Then_ConflictExceptionDuplicateData()
    {
        await SeedAsync("dup");
        await using var ctx = CreateContext();
        var manager = new TransactionManager(CreateUnitOfWork(ctx));

        var ex = await Assert.ThrowsAsync<ConflictException>(() => manager.ExecuteAsync(_ =>
        {
            ctx.Items.Add(NewItem("dup"));
            return Task.CompletedTask;
        }));

        Assert.Equal("DUPLICATE_DATA", ex.Code);
        Assert.IsType<DataConflictException>(ex.InnerException);
    }

    [Fact]
    public async Task Given_DuplicateName_When_TransactionManagerSaveChanges_Then_ConflictExceptionDuplicateData()
    {
        await SeedAsync("dup");
        await using var ctx = CreateContext();
        var manager = new TransactionManager(CreateUnitOfWork(ctx));
        ctx.Items.Add(NewItem("dup"));

        var ex = await Assert.ThrowsAsync<ConflictException>(() => manager.SaveChangesAsync());

        Assert.Equal("DUPLICATE_DATA", ex.Code);
    }

    [Fact]
    public async Task Given_TwoContextsModifySameRow_When_SecondSaves_Then_DataConcurrencyException()
    {
        var id = await SeedAsync("orig");
        await using var c1 = CreateContext();
        await using var c2 = CreateContext();
        var i1 = await c1.Items.SingleAsync(i => i.Id == id);
        var i2 = await c2.Items.SingleAsync(i => i.Id == id);
        i1.Name = "first";
        i2.Name = "second";

        await c1.SaveChangesAsync();
        var ex = await Assert.ThrowsAsync<DataConcurrencyException>(() => CreateUnitOfWork(c2).SaveChangesAsync());

        Assert.IsAssignableFrom<DbUpdateConcurrencyException>(ex.InnerException);
        Assert.Equal(["first"], await ReadNamesAsync());
    }

    [Fact]
    public async Task Given_TwoContextsModifySameRow_When_SecondSavesViaTransactionManager_Then_ConflictExceptionConcurrency()
    {
        var id = await SeedAsync("orig");
        await using var c1 = CreateContext();
        await using var c2 = CreateContext();
        var i1 = await c1.Items.SingleAsync(i => i.Id == id);
        var i2 = await c2.Items.SingleAsync(i => i.Id == id);
        i1.Name = "first";
        i2.Name = "second";
        await c1.SaveChangesAsync();

        var manager = new TransactionManager(CreateUnitOfWork(c2));
        var ex = await Assert.ThrowsAsync<ConflictException>(() => manager.ExecuteAsync(_ => Task.CompletedTask));

        Assert.Equal("CONCURRENCY_CONFLICT", ex.Code);
        Assert.IsType<DataConcurrencyException>(ex.InnerException);
    }

    [Fact]
    public async Task Given_ResultOverload_When_ExecuteInTransaction_Then_ReturnsValueAndCommits()
    {
        await using var ctx = CreateContext();
        var uow = CreateUnitOfWork(ctx);

        var result = await uow.ExecuteInTransactionAsync(_ =>
        {
            ctx.Items.Add(NewItem("a"));
            return Task.FromResult(42);
        });

        Assert.Equal(42, result);
        Assert.Equal(["a"], await ReadNamesAsync());
    }

    [Fact]
    public async Task Given_ResultOverload_When_ViaTransactionManager_Then_ReturnsValue()
    {
        await using var ctx = CreateContext();
        var manager = new TransactionManager(CreateUnitOfWork(ctx));

        var result = await manager.ExecuteAsync(_ =>
        {
            ctx.Items.Add(NewItem("a"));
            return Task.FromResult("ok");
        });

        Assert.Equal("ok", result);
        Assert.Equal(["a"], await ReadNamesAsync());
    }

    [Fact]
    public async Task Given_PreCancelledToken_When_ExecuteInTransaction_Then_OperationCanceledAndNothingPersisted()
    {
        await using var ctx = CreateContext();
        var uow = CreateUnitOfWork(ctx);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => uow.ExecuteInTransactionAsync(_ =>
        {
            ctx.Items.Add(NewItem("a"));
            return Task.CompletedTask;
        }, cancellationToken: cts.Token));

        Assert.False(uow.HasActiveTransaction);
        Assert.Empty(await ReadNamesAsync());
    }

    [Fact]
    public async Task Given_PreCancelledToken_When_TransactionManagerExecute_Then_OperationCanceledNotTranslated()
    {
        await using var ctx = CreateContext();
        var manager = new TransactionManager(CreateUnitOfWork(ctx));
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => manager.ExecuteAsync(_ => Task.CompletedTask, ct: cts.Token));
    }
}
