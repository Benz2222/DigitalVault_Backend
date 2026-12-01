using DigitalVault.BLL.Common;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Services.Common;
using DigitalVault.DAL;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DigitalVault.BLL;

public static class DependencyInjection
{
    /// <summary>Registers the business logic layer (and the data access layer beneath it).</summary>
    public static IServiceCollection AddBusinessLogic(this IServiceCollection services, string connectionString)
    {
        services.AddDataAccess(connectionString);
        return services.AddBusinessCore();
    }

    /// <summary>Registers the business logic layer; the connection string is resolved lazily from the service provider.</summary>
    public static IServiceCollection AddBusinessLogic(this IServiceCollection services, Func<IServiceProvider, string> connectionString)
    {
        services.AddDataAccess(connectionString);
        return services.AddBusinessCore();
    }

    private static IServiceCollection AddBusinessCore(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IClock, SystemClock>();
        services.AddSingleton<IRandomProvider, CryptoRandomProvider>();
        services.AddScoped<ITransactionManager, TransactionManager>();

        return services;
    }
}
