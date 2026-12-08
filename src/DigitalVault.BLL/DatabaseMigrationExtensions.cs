using DigitalVault.DAL.Context;
using DigitalVault.BLL.Interfaces;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DigitalVault.BLL;

public static class DatabaseMigrationExtensions
{
    /// <summary>Applies pending database migrations. Call only when <c>Database:MigrateOnStartup</c> is enabled.</summary>
    public static async Task MigrateDatabaseAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IDatabaseMigrator>().MigrateAsync(cancellationToken);
    }

    /// <summary>
    /// Dev/demo startup tasks, guarded so they never touch a shared/remote database. Migration needs
    /// <c>Database:MigrateOnStartup</c> and a local host (or <c>Database:AllowRemoteStartupMigration</c>); seeding needs
    /// <c>Database:SeedDevData</c>, Development and a local host (no override).
    /// </summary>
    public static async Task RunStartupDatabaseTasksAsync(this IServiceProvider services, IConfiguration configuration,
        bool isDevelopment, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var wantMigrate = configuration.GetValue<bool>("Database:MigrateOnStartup");
        var wantSeed = isDevelopment && configuration.GetValue<bool>("Database:SeedDevData");
        if (!wantMigrate && !wantSeed) return;

        var connectionString = configuration.GetConnectionString("Default");
        var isLocal = DatabaseTarget.IsLocal(connectionString);
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("DigitalVault.Startup");
        var hostsText = string.Join(", ", DatabaseTarget.GetHosts(connectionString));

        if (wantMigrate)
        {
            if (isLocal || configuration.GetValue<bool>("Database:AllowRemoteStartupMigration"))
            {
                await services.MigrateDatabaseAsync(cancellationToken);
            }
            else
            {
                logger.LogWarning(
                    "Skipping startup migration: database host is not local (host: {Hosts}). Apply migrations with `dotnet-ef database update`.",
                    hostsText);
            }
        }

        if (wantSeed)
        {
            if (isLocal)
            {
                await using var scope = services.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<IDevDataSeeder>().SeedAsync(cancellationToken);
            }
            else
            {
                logger.LogWarning(
                    "Skipping startup seed: database host is not local (host: {Hosts}). Dev data is never seeded into a remote database.",
                    hostsText);
            }
        }
    }
}
