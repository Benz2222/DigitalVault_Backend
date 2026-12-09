using DigitalVault.DAL.Context;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.DAL.Repositories.Implementations;

internal sealed class SubscriptionRepository : ISubscriptionRepository
{
    private readonly AppDbContext _context;

    public SubscriptionRepository(AppDbContext context)
    {
        _context = context;
    }

    public async Task<IReadOnlyList<SubscriptionPlan>> ListActivePlansAsync(CancellationToken ct = default)
        => await _context.SubscriptionPlans.AsNoTracking()
            .Where(p => p.IsActive)
            .OrderBy(p => p.Price).ThenBy(p => p.PlanId)
            .ToListAsync(ct);

    public Task<SubscriptionPlan?> GetPlanByIdAsync(int planId, CancellationToken ct = default)
        => _context.SubscriptionPlans.AsNoTracking().FirstOrDefaultAsync(p => p.PlanId == planId, ct);

    public Task<SubscriptionPlan?> GetPlanByNameAsync(string planName, CancellationToken ct = default)
        => _context.SubscriptionPlans.AsNoTracking().FirstOrDefaultAsync(p => p.PlanName == planName, ct);

    public Task<SubscriptionPlan?> GetFreePlanAsync(CancellationToken ct = default)
        => _context.SubscriptionPlans.AsNoTracking()
            .Where(p => p.Price <= 0)
            .OrderBy(p => p.PlanId)
            .FirstOrDefaultAsync(ct);

    public Task<SubscriptionPlan?> GetPlanForUpdateAsync(int planId, CancellationToken ct = default)
        => _context.SubscriptionPlans.FirstOrDefaultAsync(p => p.PlanId == planId, ct);

    public void AddPlan(SubscriptionPlan plan) => _context.SubscriptionPlans.Add(plan);

    public async Task<IReadOnlyList<UserSubscription>> ListCurrentPaidForUpdateAsync(int userId, DateTime now, CancellationToken ct = default)
        => await _context.UserSubscriptions
            .Include(s => s.Plan)
            .Where(s => s.UserId == userId && s.Status == UserSubscriptionStatus.Active && s.EndDate > now && s.Plan.Price > 0)
            .OrderByDescending(s => s.EndDate)
            .ToListAsync(ct);

    public Task<UserSubscription?> GetCurrentAsync(int userId, DateTime now, CancellationToken ct = default)
        => _context.UserSubscriptions.AsNoTracking()
            .Include(s => s.Plan)
            .Where(s => s.UserId == userId && s.Status == UserSubscriptionStatus.Active && s.EndDate > now)
            .OrderByDescending(s => s.EndDate)
            .FirstOrDefaultAsync(ct);

    public Task<UserSubscription?> GetCurrentForUpdateAsync(int userId, DateTime now, CancellationToken ct = default)
        => _context.UserSubscriptions
            .Include(s => s.Plan)
            .Where(s => s.UserId == userId && s.Status == UserSubscriptionStatus.Active && s.EndDate > now)
            .OrderByDescending(s => s.EndDate)
            .FirstOrDefaultAsync(ct);

    public Task<int> CountOpenVaultsAsync(int userId, CancellationToken ct = default)
        => _context.DigitalVaults.AsNoTracking()
            .CountAsync(v => v.OwnerId == userId && v.Status != VaultStatus.Closed, ct);

    public Task<PaymentTransaction?> GetPaymentByCodeForUpdateAsync(string paymentMethod, string transactionCode, CancellationToken ct = default)
        => _context.PaymentTransactions
            .Include(p => p.Plan)
            .FirstOrDefaultAsync(p => p.PaymentMethod == paymentMethod && p.TransactionCode == transactionCode, ct);

    public Task<PaymentTransaction?> GetOwnedPaymentByCodeForUpdateAsync(
        int userId, string paymentMethod, string transactionCode, CancellationToken ct = default)
        => _context.PaymentTransactions
            .Include(p => p.Plan)
            .FirstOrDefaultAsync(p => p.UserId == userId && p.PaymentMethod == paymentMethod && p.TransactionCode == transactionCode, ct);

    public async Task<PagedRows<PaymentRow>> GetPaymentPageAsync(int userId, int page, int pageSize, CancellationToken ct = default)
    {
        var query = _context.PaymentTransactions.AsNoTracking().Where(p => p.UserId == userId);
        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(p => p.CreatedAt).ThenByDescending(p => p.TransactionId)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(p => new { p.TransactionId, PlanName = p.Plan != null ? p.Plan.PlanName : null, p.Amount, p.PaymentMethod, p.TransactionCode, p.Status, p.CreatedAt, p.PaidAt, p.BankCode, p.ProviderResponseCode })
            .ToListAsync(ct);
        return new PagedRows<PaymentRow>(
            items.Select(p => new PaymentRow(p.TransactionId, p.PlanName, p.Amount, p.PaymentMethod, p.TransactionCode, p.Status.ToString(), p.CreatedAt, p.PaidAt, p.BankCode, p.ProviderResponseCode)).ToList(),
            total);
    }

    public void AddPayment(PaymentTransaction payment) => _context.PaymentTransactions.Add(payment);

    public void AddSubscription(UserSubscription subscription) => _context.UserSubscriptions.Add(subscription);
}
