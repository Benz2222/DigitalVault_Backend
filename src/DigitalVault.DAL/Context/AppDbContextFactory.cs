using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace DigitalVault.DAL.Context;

/// <summary>
/// Design-time only (<c>dotnet ef migrations ...</c>). Reads <c>ConnectionStrings__Default</c> and falls back to the
/// local docker-compose database. The fallback holds dev-only container credentials, never a real secret.
/// </summary>
internal sealed class AppDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    private const string LocalComposeConnectionString =
        "Host=localhost;Port=5432;Database=digitalvault;Username=digitalvault;Password=digitalvault_dev";

    public AppDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Default");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            connectionString = LocalComposeConnectionString;
        }

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(connectionString)
            .Options;
        return new AppDbContext(options);
    }
}
