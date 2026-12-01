using DigitalVault.DAL.Context;
using DigitalVault.DAL.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DigitalVault.DAL;

public static class DependencyInjection
{
    /// <summary>Registers <see cref="AppDbContext"/> (SQL Server, transient-failure retry) and <see cref="IUnitOfWork"/>.</summary>
    public static IServiceCollection AddDataAccess(this IServiceCollection services, string connectionString)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("A database connection string is required.", nameof(connectionString));
        }

        services.TryAddSingleton(TimeProvider.System);
        services.AddDbContext<AppDbContext>(o => o.UseSqlServer(
            connectionString,
            sql => sql.EnableRetryOnFailure(maxRetryCount: 3, maxRetryDelay: TimeSpan.FromSeconds(5), errorNumbersToAdd: null)));
        services.AddScoped<IUnitOfWork, UnitOfWork>();
        return services;
    }
}
