using DigitalVault.DAL.Transactions;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace DigitalVault.Tests.TestInfrastructure;

/// <summary>Creates a uniquely named database in the shared PostgreSQL test container per test instance and drops it afterwards.</summary>
public abstract class PostgresTestBase : IAsyncLifetime
{
    protected string DatabaseName { get; } = $"dv_test_{Guid.NewGuid():N}";

    protected string ConnectionString { get; private set; } = string.Empty;

    protected TestDbContext CreateContext(TimeProvider? timeProvider = null)
    {
        var options = new DbContextOptionsBuilder<TestDbContext>()
            .UseNpgsql(ConnectionString, npgsql => npgsql.EnableRetryOnFailure(3, TimeSpan.FromSeconds(1), null))
            .Options;
        return new TestDbContext(options, timeProvider);
    }

    protected static UnitOfWork CreateUnitOfWork(TestDbContext context) => new(context);

    public async Task InitializeAsync()
    {
        ConnectionString = await PostgresContainer.ConnectionStringForAsync(DatabaseName);
        await using var ctx = CreateContext();
        await ctx.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        await using var ctx = CreateContext();
        await ctx.Database.EnsureDeletedAsync();
    }
}
