using DigitalVault.DAL.Context;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.DAL.Repositories.Implementations;

internal sealed class AdminBillingRepository : IAdminBillingRepository
{
    private const string OwnerRole = "Owner";

    private readonly AppDbContext _context;

    public AdminBillingRepository(AppDbContext context)
    {
        _context = context;
    }

    public async Task<IReadOnlyList<AdminPlanRow>> ListPlansAsync(DateTime now, CancellationToken ct = default)
    {
        var plans = await _context.SubscriptionPlans.AsNoTracking()
            .OrderBy(p => p.Price).ThenBy(p => p.PlanId)
            .ToListAsync(ct);
        var counts = await _context.UserSubscriptions.AsNoTracking()
            .Where(s => s.Status == UserSubscriptionStatus.Active && s.EndDate > now)
            .GroupBy(s => s.PlanId)
            .Select(g => new { PlanId = g.Key, Count = g.Select(s => s.UserId).Distinct().Count() })
            .ToDictionaryAsync(x => x.PlanId, x => x.Count, ct);

        var result = new List<AdminPlanRow>(plans.Count);
        foreach (var plan in plans)
        {
            var count = plan.Price <= 0 ? await CountFreeSubscribersAsync(now, ct) : counts.GetValueOrDefault(plan.PlanId);
            result.Add(ToRow(plan, count));
        }

        return result;
    }

    public async Task<AdminPlanRow?> GetPlanAsync(int planId, DateTime now, CancellationToken ct = default)
    {
        var plan = await _context.SubscriptionPlans.AsNoTracking().FirstOrDefaultAsync(p => p.PlanId == planId, ct);
        if (plan is null)
        {
            return null;
        }

        var count = plan.Price <= 0
            ? await CountFreeSubscribersAsync(now, ct)
            : await _context.UserSubscriptions.AsNoTracking()
                .Where(s => s.PlanId == planId && s.Status == UserSubscriptionStatus.Active && s.EndDate > now)
                .Select(s => s.UserId).Distinct().CountAsync(ct);
        return ToRow(plan, count);
    }

    public Task<bool> PlanNameExistsAsync(string planName, int? excludePlanId, CancellationToken ct = default)
    {
        var lower = planName.Trim().ToLowerInvariant();
        return _context.SubscriptionPlans.AsNoTracking()
            .AnyAsync(p => p.PlanName.ToLower() == lower && (excludePlanId == null || p.PlanId != excludePlanId), ct);
    }

    public Task<bool> FreePlanExistsAsync(int? excludePlanId, CancellationToken ct = default)
        => _context.SubscriptionPlans.AsNoTracking()
            .AnyAsync(p => p.Price <= 0 && (excludePlanId == null || p.PlanId != excludePlanId), ct);

    public async Task<PagedRows<AdminPaymentRow>> ListPaymentsAsync(
        AdminPaymentFilter filter, int page, int pageSize, CancellationToken ct = default)
    {
        var query = _context.PaymentTransactions.AsNoTracking().AsQueryable();
        if (filter.Status is { } status)
        {
            query = query.Where(p => p.Status == status);
        }

        if (filter.PlanId is { } planId)
        {
            query = query.Where(p => p.PlanId == planId);
        }

        if (filter.UserId is { } userId)
        {
            query = query.Where(p => p.UserId == userId);
        }

        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var pattern = $"%{EscapeLike(filter.Search.Trim())}%";
            query = query.Where(p => EF.Functions.ILike(p.User.FullName, pattern, "\\") || EF.Functions.ILike(p.User.Email, pattern, "\\"));
        }

        if (!string.IsNullOrWhiteSpace(filter.TransactionCode))
        {
            var pattern = $"%{EscapeLike(filter.TransactionCode.Trim())}%";
            query = query.Where(p =>
                (p.TransactionCode != null && EF.Functions.ILike(p.TransactionCode, pattern, "\\"))
                || (p.ProviderTransactionNo != null && EF.Functions.ILike(p.ProviderTransactionNo, pattern, "\\")));
        }

        if (filter.FromUtc is { } from)
        {
            query = query.Where(p => p.CreatedAt >= from);
        }

        if (filter.ToUtc is { } to)
        {
            query = query.Where(p => p.CreatedAt <= to);
        }

        var total = await query.CountAsync(ct);
        var items = await Project(query
            .OrderByDescending(p => p.CreatedAt).ThenByDescending(p => p.TransactionId)
            .Skip((page - 1) * pageSize).Take(pageSize))
            .ToListAsync(ct);
        return new PagedRows<AdminPaymentRow>(items, total);
    }

    public Task<AdminPaymentRow?> GetPaymentAsync(long transactionId, CancellationToken ct = default)
        => Project(_context.PaymentTransactions.AsNoTracking().Where(p => p.TransactionId == transactionId))
            .FirstOrDefaultAsync(ct);

    public async Task<PagedRows<AdminSubscriptionRow>> ListSubscriptionsAsync(
        AdminSubscriptionFilter filter, DateTime now, int page, int pageSize, CancellationToken ct = default)
    {
        var query = _context.UserSubscriptions.AsNoTracking().AsQueryable();
        if (filter.PlanId is { } planId)
        {
            query = query.Where(s => s.PlanId == planId);
        }

        if (filter.Status is { } status)
        {
            query = status switch
            {
                UserSubscriptionStatus.Active => query.Where(s => s.Status == UserSubscriptionStatus.Active && s.EndDate > now),
                UserSubscriptionStatus.Expired => query.Where(s =>
                    s.Status == UserSubscriptionStatus.Expired || (s.Status == UserSubscriptionStatus.Active && s.EndDate <= now)),
                _ => query.Where(s => s.Status == UserSubscriptionStatus.Cancelled),
            };
        }

        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var pattern = $"%{EscapeLike(filter.Search.Trim())}%";
            query = query.Where(s => EF.Functions.ILike(s.User.FullName, pattern, "\\") || EF.Functions.ILike(s.User.Email, pattern, "\\"));
        }

        if (filter.FromUtc is { } from)
        {
            query = query.Where(s => s.CreatedAt >= from);
        }

        if (filter.ToUtc is { } to)
        {
            query = query.Where(s => s.CreatedAt <= to);
        }

        var total = await query.CountAsync(ct);
        var items = await ProjectSubscriptions(query
            .OrderByDescending(s => s.CreatedAt).ThenByDescending(s => s.SubscriptionId)
            .Skip((page - 1) * pageSize).Take(pageSize))
            .ToListAsync(ct);
        return new PagedRows<AdminSubscriptionRow>(items, total);
    }

    public async Task<IReadOnlyList<AdminSubscriptionRow>> ListUserSubscriptionsAsync(int userId, CancellationToken ct = default)
        => await ProjectSubscriptions(_context.UserSubscriptions.AsNoTracking().Where(s => s.UserId == userId)
                .OrderByDescending(s => s.CreatedAt).ThenByDescending(s => s.SubscriptionId))
            .ToListAsync(ct);

    public Task<AdminBillingUserRow?> GetUserAsync(int userId, CancellationToken ct = default)
        => _context.Users.AsNoTracking()
            .Where(u => u.UserId == userId)
            .Select(u => new AdminBillingUserRow(u.UserId, u.Email, u.FullName, u.Roles.Any(r => r.RoleName == OwnerRole)))
            .FirstOrDefaultAsync(ct);

    private Task<int> CountFreeSubscribersAsync(DateTime now, CancellationToken ct)
        => _context.Users.AsNoTracking()
            .Where(u => u.Status == UserStatus.Active
                        && u.Roles.Any(r => r.RoleName == OwnerRole)
                        && !_context.UserSubscriptions.Any(s =>
                            s.UserId == u.UserId && s.Status == UserSubscriptionStatus.Active && s.EndDate > now && s.Plan.Price > 0))
            .CountAsync(ct);

    private static AdminPlanRow ToRow(SubscriptionPlan p, int subscribers)
        => new(p.PlanId, p.PlanName, p.Price, p.DurationDays, p.MaxVaults, p.MaxStorageBytes, p.IsActive, p.CreatedAt, p.UpdatedAt, subscribers);

    private static IQueryable<AdminPaymentRow> Project(IQueryable<PaymentTransaction> query)
        => query.Select(p => new AdminPaymentRow(
            p.TransactionId, p.UserId, p.User.Email, p.User.FullName, p.PlanId,
            p.Plan != null ? p.Plan.PlanName : null, p.Amount, p.Status, p.TransactionCode, p.ProviderTransactionNo,
            p.BankCode, p.ProviderResponseCode, p.ProviderTransactionStatus, p.ConfirmedBy, p.CreatedAt, p.PaidAt));

    private static IQueryable<AdminSubscriptionRow> ProjectSubscriptions(IQueryable<UserSubscription> query)
        => query.Select(s => new AdminSubscriptionRow(
            s.SubscriptionId, s.UserId, s.User.Email, s.User.FullName, s.PlanId, s.Plan.PlanName,
            s.Status, s.StartDate, s.EndDate, s.CreatedAt, s.Source));

    private static string EscapeLike(string value)
        => value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);
}
