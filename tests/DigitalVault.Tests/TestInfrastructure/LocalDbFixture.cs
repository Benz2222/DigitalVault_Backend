using DigitalVault.DAL.Transactions;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.Tests.TestInfrastructure;

/// <summary>
/// One uniquely named LocalDB database per test class (xUnit class fixture), created with EnsureCreated and dropped afterwards.
/// Tests sharing the fixture must use unique data (see <see cref="GraphBuilder"/>), never rely on empty tables.
/// </summary>
public sealed class LocalDbFixture : IAsyncLifetime
{
    public string DatabaseName { get; } = $"DigitalVault_Test_{Guid.NewGuid():N}";

    public string ConnectionString =>
        $"Server=(localdb)\\MSSQLLocalDB;Database={DatabaseName};Trusted_Connection=True;TrustServerCertificate=True;MultipleActiveResultSets=False";

    public TestDbContext CreateContext(TimeProvider? timeProvider = null)
    {
        var options = new DbContextOptionsBuilder<TestDbContext>()
            .UseSqlServer(ConnectionString, sql => sql.EnableRetryOnFailure(3, TimeSpan.FromSeconds(1), null))
            .Options;
        return new TestDbContext(options, timeProvider);
    }

    public UnitOfWork CreateUnitOfWork(TestDbContext context) => new(context);

    public async Task InitializeAsync()
    {
        await using var ctx = CreateContext();
        await ctx.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync()
    {
        await using var ctx = CreateContext();
        await ctx.Database.EnsureDeletedAsync();
    }
}
