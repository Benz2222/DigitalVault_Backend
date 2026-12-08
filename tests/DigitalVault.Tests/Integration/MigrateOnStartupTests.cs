using DigitalVault.DAL.Context;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace DigitalVault.Tests.Integration;

/// <summary>Database:MigrateOnStartup controls whether the API host applies migrations to a real (container) database.</summary>
public sealed class MigrateOnStartupTests : IAsyncLifetime
{
    private readonly string _database = $"dv_boot_{Guid.NewGuid():N}";
    private string _connectionString = string.Empty;

    public async Task InitializeAsync()
    {
        _connectionString = await TestInfrastructure.PostgresContainer.ConnectionStringForAsync(_database);
        // Empty database (no tables, no migration history).
        var admin = new NpgsqlConnectionStringBuilder(_connectionString) { Database = "postgres", Pooling = false }.ConnectionString;
        await using var conn = new NpgsqlConnection(admin);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand($"CREATE DATABASE \"{_database}\"", conn);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        await using var ctx = CreateContext();
        await ctx.Database.EnsureDeletedAsync();
    }

    private AppDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(_connectionString).Options);

    // Production keeps the test independent of any Development user-secrets (possibly a shared database).
    private sealed class Factory(string connectionString, string? migrate) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            // Required auth settings outside Development (keys, SMTP); unrelated to what these tests check.
            foreach (var setting in TestInfrastructure.AuthApiFactory.Defaults().Where(s => s.Key != "Database:MigrateOnStartup"))
            {
                builder.UseSetting(setting.Key, setting.Value);
            }

            builder.UseSetting("ConnectionStrings:Default", connectionString);
            if (migrate is not null) builder.UseSetting("Database:MigrateOnStartup", migrate);
        }
    }

    [Fact]
    public async Task Given_MigrateOnStartupTrue_When_HostStarts_Then_SchemaAndSeedApplied_AndSecondStartIsIdempotent()
    {
        for (var i = 0; i < 2; i++)
        {
            await using var factory = new Factory(_connectionString, "true");
            using var client = factory.CreateClient();
            Assert.True((await client.GetAsync("/health")).IsSuccessStatusCode);
        }

        await using var ctx = CreateContext();
        Assert.Empty(await ctx.Database.GetPendingMigrationsAsync());
        Assert.Equal(5, await ctx.Roles.CountAsync());
    }

    [Fact]
    public async Task Given_RemoteHost_When_MigrateOnStartupTrue_Then_MigrationSkipped_AndHostStillStarts()
    {
        // Unreachable remote host: if the guard did not skip migration, startup would throw on connect.
        const string remote = "Host=aws-1-ap-northeast-1.pooler.supabase.invalid;Database=x;Username=u;Password=p;Timeout=2";
        await using var factory = new Factory(remote, "true");
        using var client = factory.CreateClient();
        Assert.True((await client.GetAsync("/health")).IsSuccessStatusCode);
    }

    [Theory]
    [InlineData("false")]
    [InlineData(null)]
    public async Task Given_MigrateOnStartupFalseOrAbsent_When_HostStarts_Then_DatabaseUntouched(string? migrate)
    {
        await using (var factory = new Factory(_connectionString, migrate))
        {
            using var client = factory.CreateClient();
            Assert.True((await client.GetAsync("/health")).IsSuccessStatusCode);
        }

        await using var ctx = CreateContext();
        Assert.Empty(await ctx.Database.GetAppliedMigrationsAsync());
        Assert.NotEmpty(await ctx.Database.GetPendingMigrationsAsync());
    }
}
