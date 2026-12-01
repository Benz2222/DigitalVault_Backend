using System.Data;
using DigitalVault.Tests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.Tests.Integration;

/// <summary>PostgreSQL serialization failure (40001) under Serializable isolation is retried by the execution strategy.</summary>
public sealed class SerializationFailureTests : PostgresTestBase
{
    [Fact]
    public async Task Given_WriteSkewUnderSerializable_When_OneTransactionFails40001_Then_ItIsRetriedAndBothCommit()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var bothHaveRead = new CountdownEvent(2);
        var attemptsA = 0;
        var attemptsB = 0;

        await using var ctxA = CreateContext();
        await using var ctxB = CreateContext();
        var uowA = CreateUnitOfWork(ctxA);
        var uowB = CreateUnitOfWork(ctxB);

        Task taskA = null!;
        taskA = Task.Run(() => uowA.ExecuteInTransactionAsync(async ct =>
        {
            var attempt = Interlocked.Increment(ref attemptsA);
            _ = await ctxA.Items.CountAsync(ct);
            if (attempt == 1)
            {
                bothHaveRead.Signal();
                await Task.Run(() => bothHaveRead.Wait(ct), ct);
            }

            ctxA.Items.Add(new TestItem { Id = Guid.NewGuid(), Name = "a-item" });
        }, IsolationLevel.Serializable, timeout.Token));

        var taskB = Task.Run(() => uowB.ExecuteInTransactionAsync(async ct =>
        {
            var attempt = Interlocked.Increment(ref attemptsB);
            _ = await ctxB.Items.CountAsync(ct);
            if (attempt == 1)
            {
                bothHaveRead.Signal();
                await Task.Run(() => bothHaveRead.Wait(ct), ct);
                // Let A try to finish first so that B closes the rw-dependency cycle.
                await Task.WhenAny(taskA, Task.Delay(TimeSpan.FromSeconds(3), ct));
            }

            ctxB.Items.Add(new TestItem { Id = Guid.NewGuid(), Name = "b-item" });
        }, IsolationLevel.Serializable, timeout.Token));

        await Task.WhenAll(taskA, taskB);

        Assert.True(attemptsA + attemptsB >= 3, $"Expected one serialization failure + retry, attempts A={attemptsA} B={attemptsB}.");
        await using var fresh = CreateContext();
        Assert.Equal(["a-item", "b-item"], await fresh.Items.AsNoTracking().Select(i => i.Name).OrderBy(n => n).ToListAsync());
    }
}
