using DigitalVault.DAL.Transactions;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.Tests.TestInfrastructure;

/// <summary>Creates a uniquely named LocalDB database per test instance and drops it afterwards.</summary>
public abstract class LocalDbTestBase : IAsyncLifetime
{
    protected string DatabaseName { get; } = $"DigitalVault_Test_{Guid.NewGuid():N}";

    protected string ConnectionString =>
        $"Server=(localdb)\\MSSQLLocalDB;Database={DatabaseName};Trusted_Connection=True;TrustServerCertificate=True;MultipleActiveResultSets=False";

    protected TestDbContext CreateContext(TimeProvider? timeProvider = null)
    {
        var options = new DbContextOptionsBuilder<TestDbContext>()
            .UseSqlServer(ConnectionString, sql => sql.EnableRetryOnFailure(3, TimeSpan.FromSeconds(1), null))
            .Options;
        return new TestDbContext(options, timeProvider);
    }

    protected static UnitOfWork CreateUnitOfWork(TestDbContext context) => new(context);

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
