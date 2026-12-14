using DigitalVault.DAL.Context;
using DigitalVault.DAL.Repositories.Implementations;
using DigitalVault.DAL.Repositories.Interfaces;
using DigitalVault.DAL.FileStore;
using DigitalVault.DAL.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DigitalVault.DAL;

public static class DependencyInjection
{
    /// <summary>Registers <see cref="AppDbContext"/> (PostgreSQL/Npgsql, transient-failure retry) and <see cref="IUnitOfWork"/>.</summary>
    public static IServiceCollection AddDataAccess(this IServiceCollection services, string connectionString)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("A database connection string is required.", nameof(connectionString));
        }

        return services.AddDataAccess(_ => connectionString);
    }

    /// <summary>
    /// Same as the string overload, but the connection string is resolved lazily from the service provider
    /// (so the host's FINAL configuration, including test overrides, is the one used).
    /// </summary>
    public static IServiceCollection AddDataAccess(this IServiceCollection services, Func<IServiceProvider, string> connectionString)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(connectionString);

        services.TryAddSingleton(TimeProvider.System);
        services.AddDbContext<AppDbContext>((sp, o) => o.UseNpgsql(
            connectionString(sp),
            npgsql => npgsql.EnableRetryOnFailure(maxRetryCount: 3, maxRetryDelay: TimeSpan.FromSeconds(5), errorCodesToAdd: null)));
        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped<IDatabaseMigrator, DatabaseMigrator>();
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IRefreshTokenRepository, RefreshTokenRepository>();
        services.AddScoped<IOtpChallengeRepository, OtpChallengeRepository>();
        services.AddScoped<IAuditLogRepository, AuditLogRepository>();
        services.AddScoped<ILoginChallengeRepository, LoginChallengeRepository>();
        services.AddScoped<ITwoFactorRepository, TwoFactorRepository>();
        services.AddScoped<IExternalLoginRepository, ExternalLoginRepository>();
        services.AddScoped<IVaultRepository, VaultRepository>();
        services.AddScoped<IAssetRepository, AssetRepository>();
        services.AddScoped<IAllocationRepository, AllocationRepository>();
        services.AddScoped<IDocumentRepository, DocumentRepository>();
        services.AddScoped<ISubscriptionRepository, SubscriptionRepository>();
        services.AddScoped<IOwnerHandoverRepository, OwnerHandoverRepository>();
        services.AddScoped<IExecutorAssignmentRepository, ExecutorAssignmentRepository>();
        services.AddScoped<IInvitationRepository, InvitationRepository>();
        services.AddScoped<IHandoverRequestRepository, HandoverRequestRepository>();
        services.AddScoped<IConversationRepository, ConversationRepository>();
        services.AddScoped<ILegalVerificationRepository, LegalVerificationRepository>();
        services.AddScoped<IProofOfLifeRepository, ProofOfLifeRepository>();
        services.AddScoped<INotificationRepository, NotificationRepository>();
        services.AddScoped<IBeneficiaryAccessRepository, BeneficiaryAccessRepository>();
        services.AddScoped<IOwnerOverviewRepository, OwnerOverviewRepository>();
        services.AddScoped<IAdminUserRepository, AdminUserRepository>();
        services.AddScoped<IAdminHandoverRepository, AdminHandoverRepository>();
        services.AddScoped<IAdminGovernanceRepository, AdminGovernanceRepository>();
        services.AddScoped<IAdminBillingRepository, AdminBillingRepository>();
        services.AddScoped<IFileStorage, DbFileStorage>();
        return services;
    }
}
