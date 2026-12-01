using Microsoft.EntityFrameworkCore;

namespace DigitalVault.DAL.Context;

/// <summary>Applies pending EF Core migrations. Intended for development/demo startup (Database:MigrateOnStartup).</summary>
public interface IDatabaseMigrator
{
    Task MigrateAsync(CancellationToken cancellationToken = default);
}

internal sealed class DatabaseMigrator : IDatabaseMigrator
{
    private readonly AppDbContext _context;

    public DatabaseMigrator(AppDbContext context)
    {
        _context = context;
    }

    public Task MigrateAsync(CancellationToken cancellationToken = default)
        => _context.Database.MigrateAsync(cancellationToken);
}
