using System.Data;
using DigitalVault.DAL.Exceptions;
using DigitalVault.Tests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.Tests.Integration;

/// <summary>Nested-transaction rules, exception translation scope, change tracker handling and deadlock retry.</summary>
public sealed class UnitOfWorkHardeningTests : PostgresTestBase
{
    private const string IsolationSql = "SELECT current_setting('transaction_isolation') AS \"Value\"";

    private sealed class MyCustomException : Exception
    {
    }

    private static TestItem NewItem(string name) => new() { Id = Guid.NewGuid(), Name = name };

    private async Task<List<string>> ReadNamesAsync()
    {
        await using var fresh = CreateContext();
        return await fresh.Items.AsNoTracking().Select(i => i.Name).OrderBy(n => n).ToListAsync();
    }

    private async Task<Guid> SeedAsync(string name)
    {
        await using var seed = CreateContext();
        var item = NewItem(name);
        seed.Items.Add(item);
        await seed.SaveChangesAsync();
        return item.Id;
    }

    // ---- Exceptions are translated only by the outermost call ----

    [Fact]
    public async Task Given_ActiveTransaction_When_InnerJoinedCallViolatesUnique_Then_InnerSeesRawDbUpdateExceptionAndOuterTranslates()
    {
        await SeedAsync("dup");
        await using var ctx = CreateContext();
        var uow = CreateUnitOfWork(ctx);
        Exception? seenByOuter = null;

        await Assert.ThrowsAsync<DataConflictException>(() => uow.ExecuteInTransactionAsync(async ct =>
        {
            try
            {
                await uow.ExecuteInTransactionAsync(_ =>
                {
                    ctx.Items.Add(NewItem("dup"));
                    return Task.CompletedTask;
                }, cancellationToken: ct);
            }
            catch (Exception ex)
            {
                seenByOuter = ex;
                throw;
            }
        }));

        Assert.IsAssignableFrom<DbUpdateException>(seenByOuter);
        Assert.IsNotType<DataConflictException>(seenByOuter);
        Assert.Equal(["dup"], await ReadNamesAsync());
    }

    [Fact]
    public async Task Given_ActiveTransaction_When_SaveChangesViolatesUnique_Then_RawDbUpdateExceptionNotTranslated()
    {
        await SeedAsync("dup");
        await using var ctx = CreateContext();
        var uow = CreateUnitOfWork(ctx);
        Exception? seen = null;

        await Assert.ThrowsAsync<DataConflictException>(() => uow.ExecuteInTransactionAsync(async ct =>
        {
            ctx.Items.Add(NewItem("dup"));
            try
            {
                await uow.SaveChangesAsync(ct);
            }
            catch (Exception ex)
            {
                seen = ex;
                throw;
            }
        }));

        Assert.IsAssignableFrom<DbUpdateException>(seen);
        Assert.IsNotType<DataConflictException>(seen);
    }

    [Fact]
    public async Task Given_NoTransaction_When_SaveChangesViolatesUnique_Then_StillTranslated()
    {
        await SeedAsync("dup");
        await using var ctx = CreateContext();
        ctx.Items.Add(NewItem("dup"));

        await Assert.ThrowsAsync<DataConflictException>(() => CreateUnitOfWork(ctx).SaveChangesAsync());
    }

    // ---- Nested isolation guard ----

    [Theory]
    [InlineData(IsolationLevel.ReadCommitted, IsolationLevel.ReadCommitted)]
    [InlineData(IsolationLevel.ReadCommitted, IsolationLevel.ReadUncommitted)]
    [InlineData(IsolationLevel.Serializable, IsolationLevel.Serializable)]
    [InlineData(IsolationLevel.Serializable, IsolationLevel.RepeatableRead)]
    [InlineData(IsolationLevel.Serializable, IsolationLevel.ReadCommitted)]
    [InlineData(IsolationLevel.RepeatableRead, IsolationLevel.ReadCommitted)]
    public async Task Given_ActiveTransaction_When_JoinWithEqualOrWeakerIsolation_Then_Joins(IsolationLevel outer, IsolationLevel inner)
    {
        await using var ctx = CreateContext();
        var uow = CreateUnitOfWork(ctx);
        var expected = outer == IsolationLevel.Serializable ? "serializable" : outer == IsolationLevel.RepeatableRead ? "repeatable read" : "read committed";

        var level = await uow.ExecuteInTransactionAsync(async ct =>
        {
            ctx.Items.Add(NewItem("outer"));
            await uow.ExecuteInTransactionAsync(_ =>
            {
                ctx.Items.Add(NewItem("inner"));
                return Task.CompletedTask;
            }, inner, ct);
            return (await ctx.Database.SqlQueryRaw<string>(IsolationSql).ToListAsync(ct)).Single();
        }, outer);

        Assert.Equal(["inner", "outer"], await ReadNamesAsync());
        if (outer != IsolationLevel.ReadUncommitted)
        {
            Assert.Equal(expected, level); // joined call never changes the outer transaction's level
        }
    }

    [Theory]
    [InlineData(IsolationLevel.ReadCommitted, IsolationLevel.Serializable)]
    [InlineData(IsolationLevel.ReadCommitted, IsolationLevel.RepeatableRead)]
    [InlineData(IsolationLevel.RepeatableRead, IsolationLevel.Serializable)]
    public async Task Given_ActiveTransaction_When_JoinWithStricterIsolation_Then_InvalidOperationAndNothingPersisted(IsolationLevel outer, IsolationLevel inner)
    {
        await using var ctx = CreateContext();
        var uow = CreateUnitOfWork(ctx);

        await Assert.ThrowsAsync<InvalidOperationException>(() => uow.ExecuteInTransactionAsync(async ct =>
        {
            ctx.Items.Add(NewItem("outer"));
            await uow.ExecuteInTransactionAsync(_ => Task.CompletedTask, inner, ct);
        }, outer));

        Assert.False(uow.HasActiveTransaction);
        Assert.Empty(await ReadNamesAsync());
    }

    [Fact]
    public async Task Given_NestedCall_When_OuterThrows_Then_InnerChangesRolledBack_DefaultInner()
    {
        await using var ctx = CreateContext();
        var uow = CreateUnitOfWork(ctx);

        await Assert.ThrowsAsync<MyCustomException>(() => uow.ExecuteInTransactionAsync(async ct =>
        {
            await uow.ExecuteInTransactionAsync(_ =>
            {
                ctx.Items.Add(NewItem("inner"));
                return Task.CompletedTask;
            }, cancellationToken: ct);
            throw new MyCustomException();
        }, IsolationLevel.Serializable));

        Assert.Empty(await ReadNamesAsync());
    }

    // ---- Change tracker handling ----

    [Fact]
    public async Task Given_OperationThrows_When_ExecuteInTransaction_Then_ChangeTrackerCleared()
    {
        await using var ctx = CreateContext();
        var uow = CreateUnitOfWork(ctx);

        await Assert.ThrowsAsync<MyCustomException>(() => uow.ExecuteInTransactionAsync(async ct =>
        {
            ctx.Items.Add(NewItem("a"));
            await ctx.SaveChangesAsync(ct);
            ctx.Items.Add(NewItem("b"));
            throw new MyCustomException();
        }));

        Assert.Empty(ctx.ChangeTracker.Entries());
    }

    [Fact]
    public async Task Given_UniqueViolation_When_ExecuteInTransaction_Then_ChangeTrackerClearedAndContextReusable()
    {
        await SeedAsync("dup");
        await using var ctx = CreateContext();
        var uow = CreateUnitOfWork(ctx);

        await Assert.ThrowsAsync<DataConflictException>(() => uow.ExecuteInTransactionAsync(_ =>
        {
            ctx.Items.Add(NewItem("dup"));
            return Task.CompletedTask;
        }));

        Assert.Empty(ctx.ChangeTracker.Entries());

        // The same context/unit of work can be used again; no stale Added entity gets re-inserted.
        await uow.ExecuteInTransactionAsync(_ =>
        {
            ctx.Items.Add(NewItem("fresh"));
            return Task.CompletedTask;
        });
        Assert.Equal(["dup", "fresh"], await ReadNamesAsync());
    }

    [Fact]
    public async Task Given_Commit_When_ExecuteInTransaction_Then_EntitiesAcceptedAsUnchanged()
    {
        await using var ctx = CreateContext();
        var uow = CreateUnitOfWork(ctx);
        var item = NewItem("a");

        await uow.ExecuteInTransactionAsync(_ =>
        {
            ctx.Items.Add(item);
            return Task.CompletedTask;
        });

        Assert.Equal(EntityState.Unchanged, ctx.Entry(item).State);
        Assert.Equal(0, await uow.SaveChangesAsync());
        Assert.Equal(["a"], await ReadNamesAsync());
    }

    // ---- Deadlock retry ----

    [Fact]
    public async Task Given_CrossedLocks_When_DeadlockVictimRetried_Then_BothSucceedAndTrackerClearedOnRetry()
    {
        var row1 = await SeedAsync("row1");
        var row2 = await SeedAsync("row2");

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var aHoldsRow1 = new SemaphoreSlim(0);
        var bHoldsRow2 = new SemaphoreSlim(0);
        var bAttempts = 0;

        await using var ctxA = CreateContext();
        await using var ctxB = CreateContext();
        var uowA = CreateUnitOfWork(ctxA);
        var uowB = CreateUnitOfWork(ctxB);

        var taskA = Task.Run(() => uowA.ExecuteInTransactionAsync(async ct =>
        {
            // A is never the victim: its own deadlock check would only run after 60 s.
            await ctxA.Database.ExecuteSqlRawAsync("SET LOCAL deadlock_timeout = '60s'", ct);
            await ctxA.Database.ExecuteSqlAsync($"UPDATE \"TestItems\" SET \"Name\" = \"Name\" WHERE \"Id\" = {row1}", ct);
            aHoldsRow1.Release();
            await bHoldsRow2.WaitAsync(ct);
            await ctxA.Database.ExecuteSqlAsync($"UPDATE \"TestItems\" SET \"Name\" = \"Name\" WHERE \"Id\" = {row2}", ct);
        }, cancellationToken: timeout.Token));

        var taskB = Task.Run(() => uowB.ExecuteInTransactionAsync(async ct =>
        {
            var attempt = Interlocked.Increment(ref bAttempts);
            // Same name on every attempt: if the tracker were not cleared on retry, the stale Added entity
            // from attempt 1 would be inserted again and violate the unique index.
            ctxB.Items.Add(NewItem("b-item"));
            // PostgreSQL aborts the session whose deadlock check fires first: B checks after 100 ms, so B is the victim.
            await ctxB.Database.ExecuteSqlRawAsync("SET LOCAL deadlock_timeout = '100ms'", ct);
            await ctxB.Database.ExecuteSqlAsync($"UPDATE \"TestItems\" SET \"Name\" = \"Name\" WHERE \"Id\" = {row2}", ct);
            if (attempt == 1)
            {
                bHoldsRow2.Release();
                await aHoldsRow1.WaitAsync(ct);
                // Give A time to block on row2 first, so the cycle is complete when B's 100 ms check runs.
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
            }

            await ctxB.Database.ExecuteSqlAsync($"UPDATE \"TestItems\" SET \"Name\" = \"Name\" WHERE \"Id\" = {row1}", ct);
        }, cancellationToken: timeout.Token));

        await Task.WhenAll(taskA, taskB);

        Assert.Equal(2, bAttempts);
        Assert.Equal(["b-item", "row1", "row2"], await ReadNamesAsync());
    }
}
