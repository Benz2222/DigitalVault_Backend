using DigitalVault.BLL.Access;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.Integrations;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Security;
using DigitalVault.BLL.Seed;
using DigitalVault.BLL.Services.Admin;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.BLL.Services.Beneficiary;
using DigitalVault.BLL.Services.Common;
using DigitalVault.BLL.Services.Executor;
using DigitalVault.BLL.Services.Handover;
using DigitalVault.BLL.Services.Invitations;
using DigitalVault.BLL.Services.Legal;
using DigitalVault.BLL.Services.Owner;
using DigitalVault.BLL.Services.Payments;
using DigitalVault.BLL.Services.Vaults;
using DigitalVault.DAL;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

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

    private static HttpClient CreateGmailHttpClient()
        => new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
        {
            Timeout = Timeout.InfiniteTimeSpan, // each call has its own timeout from Gmail:TimeoutSeconds
        };

    private static IServiceCollection AddBusinessCore(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IClock, SystemClock>();
        services.AddSingleton<IRandomProvider, CryptoRandomProvider>();
        services.AddScoped<ITransactionManager, TransactionManager>();

        services.AddSingleton<IPasswordService, PasswordService>();
        services.AddSingleton<ITokenService, TokenService>();
        // One HttpClient for the Gmail API, owned by the singletons (pooled connections recycled so DNS changes are picked up).
        services.TryAddSingleton(sp => new GmailAccessTokenProvider(CreateGmailHttpClient(),
            sp.GetRequiredService<IOptions<GmailOptions>>(), sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<IEmailSender>(sp =>
        {
            var smtp = sp.GetRequiredService<IOptions<SmtpOptions>>().Value;
            return EmailProviderSelector.Resolve(sp.GetRequiredService<IOptions<EmailOptions>>().Value, smtp) switch
            {
                EmailProviderKind.Gmail => new GmailApiEmailSender(CreateGmailHttpClient(),
                    sp.GetRequiredService<IOptions<GmailOptions>>(), sp.GetRequiredService<GmailAccessTokenProvider>()),
                EmailProviderKind.Smtp when smtp.IsConfigured => ActivatorUtilities.CreateInstance<SmtpEmailSender>(sp),
                _ => ActivatorUtilities.CreateInstance<FileEmailSender>(sp),
            };
        });
        services.TryAddSingleton<IEmailConnectivityChecker>(sp =>
        {
            var smtp = sp.GetRequiredService<IOptions<SmtpOptions>>().Value;
            return EmailProviderSelector.Resolve(sp.GetRequiredService<IOptions<EmailOptions>>().Value, smtp) switch
            {
                EmailProviderKind.Gmail => ActivatorUtilities.CreateInstance<GmailEmailConnectivityChecker>(sp),
                EmailProviderKind.File when smtp.IsConfigured => new NullEmailConnectivityChecker(),
                _ => ActivatorUtilities.CreateInstance<SmtpEmailConnectivityChecker>(sp),
            };
        });
        services.AddScoped<IAuditService, AuditService>();
        services.AddScoped<IOtpService, OtpService>();
        services.AddSingleton<IEncryptionService, EncryptionService>();
        services.AddSingleton<ITotpService, TotpService>();
        services.AddSingleton<EmailDispatchQueue>();
        services.TryAddSingleton<IEmailDispatcher>(sp => sp.GetRequiredService<EmailDispatchQueue>());
        services.TryAddSingleton<IGoogleTokenValidator, GoogleTokenValidator>();
        services.AddScoped<SessionIssuer>();
        services.AddScoped<SignInCoordinator>();
        services.AddScoped<TwoFactorCodeChecker>();
        services.AddScoped<IAuthService, AuthService>();
        services.AddScoped<IGoogleAuthService, GoogleAuthService>();
        services.AddScoped<IAccountService, AccountService>();
        services.AddScoped<ITwoFactorService, TwoFactorService>();
        services.AddScoped<ITokenValidationService, TokenValidationService>();
        services.AddScoped<INotificationService, NotificationService>();
        services.AddScoped<INotificationQueryService, NotificationQueryService>();

        // Owner & Vaults
        services.AddSingleton<AssetSecretProtector>();
        services.AddScoped<AssetKeyProvider>();
        services.AddScoped<VaultChangeGuard>();
        services.AddScoped<IDocumentService, DocumentService>();
        services.AddScoped<IPlanLimitService, PlanLimitService>();
        services.AddScoped<ISubscriptionService, SubscriptionService>();
        services.AddScoped<IPaymentService, PaymentService>();
        services.AddScoped<IAdminBillingService, AdminBillingService>();
        services.AddScoped<IAdminVnPayService, AdminVnPayService>();
        services.AddScoped<BeneficiaryAllocator>();
        services.AddScoped<IVaultService, VaultService>();
        services.AddScoped<IAssetService, AssetService>();
        services.AddScoped<IAllocationService, AllocationService>();
        services.AddScoped<IProofOfLifeService, ProofOfLifeService>();
        services.AddScoped<IActivityService, ActivityService>();
        services.AddScoped<IOwnerHandoverService, OwnerHandoverService>();
        services.AddScoped<IOwnerOverviewService, OwnerOverviewService>();

        // Beneficiary access
        services.AddScoped<IBeneficiaryStepUpService, BeneficiaryStepUpService>();
        services.AddScoped<IBeneficiaryAccessService, BeneficiaryAccessService>();

        // Executor, Legal & Handover
        services.AddScoped<IExecutorSelectionService, ExecutorSelectionService>();
        services.AddScoped<IExecutorService, ExecutorAssignmentService>();
        services.AddScoped<IInvitationService, InvitationService>();
        services.AddScoped<IProofOfLifeMonitorService, ProofOfLifeMonitorService>();
        services.AddScoped<IOwnerHaltService, OwnerHaltService>();
        services.AddScoped<IBeneficiaryReceiptService, BeneficiaryReceiptService>();
        services.AddScoped<ICaseAccessService, CaseAccessService>();
        services.AddScoped<ILegalVerifierAssignmentService, LegalVerifierAssignmentService>();
        services.AddScoped<ISignatureService, MockSignatureService>();
        services.AddScoped<ISigningKeyService, SigningKeyService>();
        services.AddScoped<ILegalReviewService, LegalReviewService>();
        services.AddScoped<IHandoverService, HandoverService>();
        services.AddScoped<IHandoverConversationService, HandoverConversationService>();
        services.TryAddSingleton<IHandoverRealtimeNotifier, NullHandoverRealtimeNotifier>();

        // Admin governance & intervention
        services.AddScoped<IRuntimePolicyProvider, RuntimePolicyProvider>();
        services.AddScoped<IAdminUserService, AdminUserService>();
        services.AddScoped<IAdminHandoverService, AdminHandoverService>();
        services.AddScoped<IAdminGovernanceService, AdminGovernanceService>();
        services.AddScoped<IAdminAuditService, AdminAuditService>();
        services.AddScoped<IDevDataSeeder, DevDataSeeder>();

        return services;
    }
}
