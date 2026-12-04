using DigitalVault.BLL.Common;
using Microsoft.AspNetCore.Authorization;

namespace DigitalVault.API.Authorization;

/// <summary>One authorization policy per role. Resource-level checks (ownership, assignment) are done in the BLL.</summary>
public static class Policies
{
    public const string RequireAdmin = nameof(RequireAdmin);
    public const string RequireOwner = nameof(RequireOwner);
    public const string RequireExecutor = nameof(RequireExecutor);
    public const string RequireBeneficiary = nameof(RequireBeneficiary);
    public const string RequireLegalVerifier = nameof(RequireLegalVerifier);
    public const string RequireHandoverTimeline = nameof(RequireHandoverTimeline);
    public const string RequireHandoverConversation = nameof(RequireHandoverConversation);

    public static void Register(AuthorizationOptions options)
    {
        options.AddPolicy(RequireAdmin, p => p.RequireRole(RoleNames.Admin));
        options.AddPolicy(RequireOwner, p => p.RequireRole(RoleNames.Owner));
        options.AddPolicy(RequireExecutor, p => p.RequireRole(RoleNames.Executor));
        options.AddPolicy(RequireBeneficiary, p => p.RequireRole(RoleNames.Beneficiary));
        options.AddPolicy(RequireLegalVerifier, p => p.RequireRole(RoleNames.LegalVerifier));
        options.AddPolicy(RequireHandoverTimeline, p => p.RequireRole(
            RoleNames.Owner,
            RoleNames.Executor,
            RoleNames.LegalVerifier,
            RoleNames.Admin));
        options.AddPolicy(RequireHandoverConversation, p => p.RequireRole(RoleNames.Executor, RoleNames.LegalVerifier));
    }
}
