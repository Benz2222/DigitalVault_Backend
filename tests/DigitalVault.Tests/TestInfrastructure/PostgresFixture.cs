using DigitalVault.DAL.Transactions;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace DigitalVault.Tests.TestInfrastructure;

/// <summary>
/// One uniquely named PostgreSQL database per test class (xUnit class fixture) inside the shared test container,
/// created with EnsureCreated and dropped afterwards.
/// Tests sharing the fixture must use unique data (see <see cref="GraphBuilder"/>), never rely on empty tables.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    public string DatabaseName { get; } = $"dv_test_{Guid.NewGuid():N}";

    public string ConnectionString { get; private set; } = string.Empty;

    public TestDbContext CreateContext(TimeProvider? timeProvider = null)
    {
        var options = new DbContextOptionsBuilder<TestDbContext>()
            .UseNpgsql(ConnectionString, npgsql => npgsql.EnableRetryOnFailure(3, TimeSpan.FromSeconds(1), null))
            .Options;
        return new TestDbContext(options, timeProvider);
    }

    public UnitOfWork CreateUnitOfWork(TestDbContext context) => new(context);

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
