using DigitalVault.DAL.Context;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.DAL.Repositories.Implementations;

/// <summary>
/// Resolves a human-readable name for audit-log (EntityType, EntityId) pairs, one query per entity type (no N+1).
/// Shared by the admin audit log (<c>scopeUserId == null</c>: every entity) and the owner activity feed
/// (<c>scopeUserId</c> = caller: only entities that belong to the caller; anything else resolves to nothing).
/// Entity types without a safe name (or not owned by the caller) are simply absent from the result.
/// </summary>
internal static class AuditEntityNameResolver
{
    public static async Task<Dictionary<(string Type, int Id), string>> ResolveAsync(
        AppDbContext context,
        IEnumerable<(string? Type, int? Id)> references,
        int? scopeUserId,
        CancellationToken ct)
    {
        var names = new Dictionary<(string Type, int Id), string>();
        var groups = references
            .Where(r => r.Id.HasValue && !string.IsNullOrWhiteSpace(r.Type))
            .GroupBy(r => r.Type!, r => r.Id!.Value, StringComparer.Ordinal);

        foreach (var group in groups)
        {
            var ids = group.Distinct().ToArray();
            var resolved = await LookupAsync(context, group.Key, ids, scopeUserId, ct);
            foreach (var (id, name) in resolved)
            {
                names[(group.Key, id)] = name;
            }
        }

        return names;
    }

    private static async Task<IReadOnlyList<(int Id, string Name)>> LookupAsync(
        AppDbContext c, string entityType, int[] ids, int? scope, CancellationToken ct)
    {
        // "scope == null" means unscoped (admin); otherwise every case restricts to rows owned by that user.
        switch (entityType)
        {
            case "User":
                return (await c.Users.AsNoTracking()
                    .Where(u => ids.Contains(u.UserId) && (scope == null || u.UserId == scope))
                    .Select(u => new { u.UserId, u.FullName, u.Email })
                    .ToListAsync(ct))
                    .Select(u => (u.UserId, string.IsNullOrWhiteSpace(u.FullName) ? u.Email : u.FullName))
                    .ToList();

            case "Vault":
                return (await c.DigitalVaults.AsNoTracking()
                    .Where(v => ids.Contains(v.VaultId) && (scope == null || v.OwnerId == scope))
                    .Select(v => new { v.VaultId, v.VaultName })
                    .ToListAsync(ct))
                    .Select(v => (v.VaultId, v.VaultName))
                    .ToList();

            case "Asset":
                return (await c.DigitalAssets.AsNoTracking()
                    .Where(a => ids.Contains(a.AssetId) && (scope == null || a.Vault.OwnerId == scope))
                    .Select(a => new { a.AssetId, a.AssetName })
                    .ToListAsync(ct))
                    .Select(a => (a.AssetId, a.AssetName))
                    .ToList();

            case "AssetDocument":
                return (await c.AssetDocuments.AsNoTracking()
                    .Where(d => ids.Contains(d.DocumentId) && (scope == null || d.Asset.Vault.OwnerId == scope))
                    .Select(d => new { d.DocumentId, d.FileName })
                    .ToListAsync(ct))
                    .Select(d => (d.DocumentId, d.FileName))
                    .ToList();

            case "BeneficiaryAssignment":
                return (await c.BeneficiaryAssignments.AsNoTracking()
                    .Where(ba => ids.Contains(ba.AssignmentId) && (scope == null || ba.Asset.Vault.OwnerId == scope))
                    .Select(ba => new { ba.AssignmentId, ba.Asset.AssetName, BeneficiaryName = ba.Beneficiary.FullName })
                    .ToListAsync(ct))
                    .Select(ba => (ba.AssignmentId, $"{ba.AssetName} -> {ba.BeneficiaryName}"))
                    .ToList();

            case "ExecutorAssignment":
                return (await c.ExecutorAssignments.AsNoTracking()
                    .Where(ea => ids.Contains(ea.ExecutorAssignmentId) && (scope == null || ea.Vault.OwnerId == scope))
                    .Select(ea => new { ea.ExecutorAssignmentId, ea.Vault.VaultName, ExecutorName = ea.Executor.FullName })
                    .ToListAsync(ct))
                    .Select(ea => (ea.ExecutorAssignmentId, $"{ea.VaultName} ({ea.ExecutorName})"))
                    .ToList();

            case "HandoverRequest":
                return (await c.HandoverRequests.AsNoTracking()
                    .Where(hr => ids.Contains(hr.RequestId) && (scope == null || hr.Vault.OwnerId == scope))
                    .Select(hr => new { hr.RequestId, hr.CaseNumber, hr.Vault.VaultName })
                    .ToListAsync(ct))
                    .Select(hr => (hr.RequestId, $"{hr.CaseNumber} ({hr.VaultName})"))
                    .ToList();

            case "ProofOfLife":
                return (await c.ProofOfLives.AsNoTracking()
                    .Where(p => ids.Contains(p.CheckId) && (scope == null || p.UserId == scope))
                    .Select(p => new { p.CheckId, p.User.FullName, p.User.Email })
                    .ToListAsync(ct))
                    .Select(p => (p.CheckId, string.IsNullOrWhiteSpace(p.FullName) ? p.Email : p.FullName))
                    .ToList();

            case "PaymentTransaction":
            {
                // Name = "<payment method> - <plan name>" (e.g. "VNPay - Premium"); just the method when the plan is unknown.
                var longIds = ids.Select(i => (long)i).ToArray();
                return (await c.PaymentTransactions.AsNoTracking()
                    .Where(p => longIds.Contains(p.TransactionId) && (scope == null || p.UserId == scope))
                    .Select(p => new { p.TransactionId, p.PaymentMethod, PlanName = p.Plan != null ? p.Plan.PlanName : null })
                    .ToListAsync(ct))
                    .Select(p => ((int)p.TransactionId, p.PlanName is null ? p.PaymentMethod : $"{p.PaymentMethod} - {p.PlanName}"))
                    .ToList();
            }

            case "SubscriptionPlan":
                // The plan catalog is public, so a plan name is safe in any scope.
                return (await c.SubscriptionPlans.AsNoTracking()
                    .Where(p => ids.Contains(p.PlanId))
                    .Select(p => new { p.PlanId, p.PlanName })
                    .ToListAsync(ct))
                    .Select(p => (p.PlanId, p.PlanName))
                    .ToList();

            case "UserSubscription":
            {
                // Admin: "<plan> - <user email>". Owner feed: only the caller's own subscription, and just the plan name.
                var rows = await c.UserSubscriptions.AsNoTracking()
                    .Where(s => ids.Contains(s.SubscriptionId) && (scope == null || s.UserId == scope))
                    .Select(s => new { s.SubscriptionId, s.Plan.PlanName, s.User.Email })
                    .ToListAsync(ct);
                return rows
                    .Select(s => (s.SubscriptionId, scope == null ? $"{s.PlanName} - {s.Email}" : s.PlanName))
                    .ToList();
            }

            default:
                return await AdminOnly(c, entityType, ids, scope, ct);
        }
    }

    /// <summary>Handover/legal entities touch several people (executor, verifier, beneficiaries): admin only, never in a user scope.</summary>
    private static async Task<IReadOnlyList<(int Id, string Name)>> AdminOnly(
        AppDbContext c, string entityType, int[] ids, int? scope, CancellationToken ct)
    {
        if (scope is not null)
        {
            return [];
        }

        switch (entityType)
        {
            case "HandoverDocument":
                return (await c.HandoverDocuments.AsNoTracking()
                    .Where(hd => ids.Contains(hd.HandoverDocumentId))
                    .Select(hd => new { hd.HandoverDocumentId, hd.FileName })
                    .ToListAsync(ct))
                    .Select(hd => (hd.HandoverDocumentId, hd.FileName))
                    .ToList();

            case "LegalVerification":
                return (await c.LegalVerifications.AsNoTracking()
                    .Where(lv => ids.Contains(lv.VerificationId))
                    .Select(lv => new { lv.VerificationId, lv.Request.CaseNumber, lv.Round })
                    .ToListAsync(ct))
                    .Select(lv => (lv.VerificationId, $"{lv.CaseNumber} (Round {lv.Round})"))
                    .ToList();

            case "HandoverCase":
                return (await c.HandoverCases.AsNoTracking()
                    .Where(hc => ids.Contains(hc.HandoverId))
                    .Select(hc => new { hc.HandoverId, hc.Request.CaseNumber, BeneficiaryName = hc.Assignment.Beneficiary.FullName })
                    .ToListAsync(ct))
                    .Select(hc => (hc.HandoverId, $"{hc.CaseNumber} -> {hc.BeneficiaryName}"))
                    .ToList();

            case "DigitalSignature":
                return (await c.DigitalSignatures.AsNoTracking()
                    .Where(ds => ids.Contains(ds.SignatureId))
                    .Select(ds => new { ds.SignatureId, ds.Verification.Request.CaseNumber, SignerName = ds.Signer.FullName })
                    .ToListAsync(ct))
                    .Select(ds => (ds.SignatureId, $"{ds.CaseNumber} ({ds.SignerName})"))
                    .ToList();

            default:
                return [];
        }
    }
}
