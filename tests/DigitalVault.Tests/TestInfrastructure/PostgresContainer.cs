using Npgsql;
using Testcontainers.PostgreSql;

namespace DigitalVault.Tests.TestInfrastructure;

/// <summary>
/// ONE PostgreSQL container per test run (started lazily on first use, removed by Testcontainers' resource reaper when the
/// test process ends). Every test class creates its own uniquely named database inside it.
/// Docker must be running to execute the integration tests.
/// </summary>
public static class PostgresContainer
{
    private static readonly Lazy<Task<PostgreSqlContainer>> Container = new(StartAsync);

    private static async Task<PostgreSqlContainer> StartAsync()
    {
        var container = new PostgreSqlBuilder("postgres:17")
            .WithCommand("-c", "max_connections=300")
            .Build();
        await container.StartAsync();
        return container;
    }

    /// <summary>Connection string (pooling on) to a database of the shared container.</summary>
    public static async Task<string> ConnectionStringForAsync(string database)
    {
        var container = await Container.Value;
        return new NpgsqlConnectionStringBuilder(container.GetConnectionString())
        {
            Database = database,
            MaxPoolSize = 20,
        }.ConnectionString;
    }
}
