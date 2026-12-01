using DigitalVault.DAL.Context;
using Microsoft.Extensions.DependencyInjection;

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
}
