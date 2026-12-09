using System.Globalization;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.DTOs.Admin;
using DigitalVault.BLL.DTOs.Common;
using DigitalVault.BLL.DTOs.Payments;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Integrations.VnPay;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.BLL.Services.Owner;
using DigitalVault.BLL.Services.Payments;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;

namespace DigitalVault.BLL.Services.Admin;

public sealed class AdminBillingService : IAdminBillingService
{
    private const int MaxAttempts = 3;
    private const int MaxDays = 3650;
    private const string PlanEntity = "SubscriptionPlan";
    private const string SubscriptionEntity = "UserSubscription";

    private readonly IAdminBillingRepository _billing;
    private readonly ISubscriptionRepository _subscriptions;
    private readonly IDocumentRepository _documents;
    private readonly IPlanLimitService _limits;
    private readonly IAuditService _audit;
    private readonly ITransactionManager _tx;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;

    public AdminBillingService(
        IAdminBillingRepository billing,
        ISubscriptionRepository subscriptions,
        IDocumentRepository documents,
        IPlanLimitService limits,
        IAuditService audit,
        ITransactionManager tx,
        ICurrentUser currentUser,
        IClock clock)
    {
        _billing = billing;
        _subscriptions = subscriptions;
        _documents = documents;
        _limits = limits;
        _audit = audit;
        _tx = tx;
        _currentUser = currentUser;
        _clock = clock;
    }

    // ---- Plans

    public async Task<IReadOnlyList<AdminPlanDto>> ListPlansAsync(CancellationToken ct = default)
        => (await _billing.ListPlansAsync(_clock.UtcNow, ct)).Select(ToDto).ToList();

    public async Task<AdminPlanDto> CreatePlanAsync(CreateSubscriptionPlanRequest request, CancellationToken ct = default)
    {
        var actor = _currentUser.RequireUserId();
        var name = NormalizeName(request.Name);
        ValidatePlanShape(request.Price, request.DurationDays, request.MaxVaults, request.MaxStorageBytes);
        var isFree = request.Price == 0;

        var planId = await _tx.ExecuteAsync(async token =>
        {
            if (await _billing.PlanNameExistsAsync(name, null, token))
            {
                throw new ConflictException("A plan with this name already exists.", "PLAN_NAME_DUPLICATE");
            }

            if (isFree && await _billing.FreePlanExistsAsync(null, token))
            {
                throw new ConflictException("A free plan already exists.", "FREE_PLAN_ALREADY_EXISTS");
            }

            var plan = new SubscriptionPlan
            {
                PlanName = name,
                Price = request.Price,
                DurationDays = isFree ? 0 : request.DurationDays,
                MaxVaults = request.MaxVaults,
                MaxStorageBytes = request.MaxStorageBytes,
                IsActive = request.IsActive,
            };
            _subscriptions.AddPlan(plan);
            await _tx.SaveChangesAsync(token); // identity key needed for the audit entry
            _audit.Record(AuditActions.AdminPlanCreated, actor, AuditResults.Success, PlanEntity, plan.PlanId,
                $"name={plan.PlanName}; price={Fmt(plan.Price)}; durationDays={plan.DurationDays}; maxVaults={plan.MaxVaults}; maxStorageBytes={plan.MaxStorageBytes}; isActive={plan.IsActive}");
            return plan.PlanId;
        }, ct: ct);

        return await GetPlanDtoAsync(planId, ct);
    }

    public async Task<AdminPlanDto> UpdatePlanAsync(int planId, UpdateSubscriptionPlanRequest request, CancellationToken ct = default)
    {
        var actor = _currentUser.RequireUserId();
        var name = NormalizeName(request.Name);
        ValidatePlanShape(request.Price, request.DurationDays, request.MaxVaults, request.MaxStorageBytes);

        await ConcurrencyRetry.RunAsync(MaxAttempts, _ => _tx.ExecuteAsync(async token =>
        {
            var plan = await _subscriptions.GetPlanForUpdateAsync(planId, token) ?? throw new NotFoundException("The plan was not found.");
            var wasFree = plan.Price <= 0;
            var becomesFree = request.Price == 0;

            if (wasFree && !becomesFree)
            {
                throw new BusinessRuleException("The free plan cannot be made a paid plan.", "FREE_PLAN_PROTECTED");
            }

            if (await _billing.PlanNameExistsAsync(name, planId, token))
            {
                throw new ConflictException("A plan with this name already exists.", "PLAN_NAME_DUPLICATE");
            }

            if (!wasFree && becomesFree && await _billing.FreePlanExistsAsync(planId, token))
            {
                throw new ConflictException("A free plan already exists.", "FREE_PLAN_ALREADY_EXISTS");
            }

            var durationDays = becomesFree ? 0 : request.DurationDays;
            var changes = new List<string>();
            Track(changes, "name", plan.PlanName, name);
            Track(changes, "price", Fmt(plan.Price), Fmt(request.Price));
            Track(changes, "durationDays", plan.DurationDays, durationDays);
            Track(changes, "maxVaults", plan.MaxVaults, request.MaxVaults);
            Track(changes, "maxStorageBytes", plan.MaxStorageBytes, request.MaxStorageBytes);

            plan.PlanName = name;
            plan.Price = request.Price;
            plan.DurationDays = durationDays;
            plan.MaxVaults = request.MaxVaults;
            plan.MaxStorageBytes = request.MaxStorageBytes;

            _audit.Record(AuditActions.AdminPlanUpdated, actor, AuditResults.Success, PlanEntity, plan.PlanId,
                changes.Count == 0 ? "no changes" : string.Join("; ", changes));
            return 0;
        }, ct: ct));

        return await GetPlanDtoAsync(planId, ct);
    }

    public async Task<AdminPlanDto> SetPlanActiveAsync(int planId, bool isActive, CancellationToken ct = default)
    {
        var actor = _currentUser.RequireUserId();

        await ConcurrencyRetry.RunAsync(MaxAttempts, _ => _tx.ExecuteAsync(async token =>
        {
            var plan = await _subscriptions.GetPlanForUpdateAsync(planId, token) ?? throw new NotFoundException("The plan was not found.");
            if (!isActive && plan.Price <= 0)
            {
                throw new BusinessRuleException("The free plan cannot be deactivated.", "FREE_PLAN_PROTECTED");
            }

            if (plan.IsActive == isActive)
            {
                return 0; // already in the requested state: nothing changed, nothing to audit
            }

            plan.IsActive = isActive;
            _audit.Record(isActive ? AuditActions.AdminPlanActivated : AuditActions.AdminPlanDeactivated, actor,
                AuditResults.Success, PlanEntity, plan.PlanId, $"name={plan.PlanName}");
            return 0;
        }, ct: ct));

        return await GetPlanDtoAsync(planId, ct);
    }

    // ---- Payments

    public async Task<PagedResult<AdminPaymentDto>> ListPaymentsAsync(
        string? status, int? planId, int? userId, string? search, string? transactionCode,
        DateTime? from, DateTime? to, int page, int pageSize, CancellationToken ct = default)
    {
        PagingRules.Validate(page, pageSize);
        var (fromUtc, toUtc) = NormalizeRange(from, to);

        PaymentStatus? parsed = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!Enum.TryParse<PaymentStatus>(status.Trim(), true, out var s) || !Enum.IsDefined(s))
            {
                throw new ValidationException("One or more validation errors occurred.",
                    new Dictionary<string, string[]> { ["status"] = [$"Status must be one of: {string.Join(", ", Enum.GetNames<PaymentStatus>())}."] });
            }

            parsed = s;
        }

        var rows = await _billing.ListPaymentsAsync(
            new AdminPaymentFilter(parsed, planId, userId, search, transactionCode, fromUtc, toUtc), page, pageSize, ct);
        return new PagedResult<AdminPaymentDto>(rows.Items.Select(ToDto).ToList(), page, pageSize, rows.TotalCount);
    }

    public async Task<AdminPaymentDto> GetPaymentAsync(long transactionId, CancellationToken ct = default)
        => ToDto(await _billing.GetPaymentAsync(transactionId, ct) ?? throw new NotFoundException("The payment was not found."));

    // ---- Subscriptions

    public async Task<PagedResult<AdminSubscriptionDto>> ListSubscriptionsAsync(
        int? planId, string? status, string? search, DateTime? from, DateTime? to, int page, int pageSize, CancellationToken ct = default)
    {
        PagingRules.Validate(page, pageSize);
        var (fromUtc, toUtc) = NormalizeRange(from, to);

        UserSubscriptionStatus? parsed = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!Enum.TryParse<UserSubscriptionStatus>(status.Trim(), true, out var s) || !Enum.IsDefined(s))
            {
                throw new ValidationException("One or more validation errors occurred.",
                    new Dictionary<string, string[]> { ["status"] = [$"Status must be one of: {string.Join(", ", Enum.GetNames<UserSubscriptionStatus>())}."] });
            }

            parsed = s;
        }

        var now = _clock.UtcNow;
        var rows = await _billing.ListSubscriptionsAsync(new AdminSubscriptionFilter(planId, parsed, search, fromUtc, toUtc), now, page, pageSize, ct);
        return new PagedResult<AdminSubscriptionDto>(rows.Items.Select(r => ToDto(r, now)).ToList(), page, pageSize, rows.TotalCount);
    }

    public async Task<AdminOwnerSubscriptionDto> GetOwnerSubscriptionAsync(int userId, CancellationToken ct = default)
    {
        var user = await RequireOwnerAsync(userId, ct);
        return await BuildOwnerDtoAsync(user, ct);
    }

    public async Task<AdminOwnerSubscriptionDto> GrantSubscriptionAsync(int userId, GrantSubscriptionRequest request, CancellationToken ct = default)
    {
        var actor = _currentUser.RequireUserId();
        var reason = RequireReason(request.Reason);
        if (request.DurationDays is { } d && d is < 1 or > MaxDays)
        {
            throw Invalid("durationDays", $"Duration must be between 1 and {MaxDays} days.");
        }

        var user = await RequireOwnerAsync(userId, ct);
        var plan = await _subscriptions.GetPlanByIdAsync(request.PlanId, ct) ?? throw new NotFoundException("The plan was not found.");
        if (plan.Price <= 0)
        {
            throw new BusinessRuleException("The free plan cannot be granted; cancel the paid subscription instead.", "FREE_PLAN_NOT_GRANTABLE");
        }

        if (!plan.IsActive)
        {
            throw new BusinessRuleException("This plan is not active.", "PLAN_NOT_PURCHASABLE");
        }

        var days = request.DurationDays ?? plan.DurationDays;
        if (days < 1)
        {
            throw Invalid("durationDays", "The plan has no duration; give durationDays.");
        }

        await ConcurrencyRetry.RunAsync(MaxAttempts, _ => _tx.ExecuteAsync(async token =>
        {
            var subscription = await SubscriptionActivation.ApplyAsync(
                _subscriptions, userId, plan.PlanId, days, SubscriptionSource.AdminGrant, _clock.UtcNow, token);
            await _tx.SaveChangesAsync(token); // identity key needed for the audit entry
            _audit.Record(AuditActions.AdminSubscriptionGranted, actor, AuditResults.Success, SubscriptionEntity, subscription.SubscriptionId,
                $"reason={reason}; userId={userId}; planId={plan.PlanId}; days={days}");
            return 0;
        }, ct: ct));

        return await BuildOwnerDtoAsync(user, ct);
    }

    public async Task<AdminOwnerSubscriptionDto> ExtendSubscriptionAsync(int userId, ExtendSubscriptionRequest request, CancellationToken ct = default)
    {
        var actor = _currentUser.RequireUserId();
        var reason = RequireReason(request.Reason);
        if (request.Days is < 1 or > MaxDays)
        {
            throw Invalid("days", $"Days must be between 1 and {MaxDays}.");
        }

        var user = await RequireOwnerAsync(userId, ct);

        await ConcurrencyRetry.RunAsync(MaxAttempts, _ => _tx.ExecuteAsync(async token =>
        {
            var current = await _subscriptions.GetCurrentForUpdateAsync(userId, _clock.UtcNow, token);
            if (current is null || current.Plan.Price <= 0)
            {
                throw NotActive();
            }

            current.EndDate = current.EndDate.AddDays(request.Days);
            _audit.Record(AuditActions.AdminSubscriptionExtended, actor, AuditResults.Success, SubscriptionEntity, current.SubscriptionId,
                $"reason={reason}; userId={userId}; planId={current.PlanId}; days={request.Days}");
            return 0;
        }, ct: ct));

        return await BuildOwnerDtoAsync(user, ct);
    }

    public async Task<AdminOwnerSubscriptionDto> CancelSubscriptionAsync(int userId, CancelSubscriptionRequest request, CancellationToken ct = default)
    {
        var actor = _currentUser.RequireUserId();
        var reason = RequireReason(request.Reason);
        var user = await RequireOwnerAsync(userId, ct);

        await ConcurrencyRetry.RunAsync(MaxAttempts, _ => _tx.ExecuteAsync(async token =>
        {
            var current = await _subscriptions.ListCurrentPaidForUpdateAsync(userId, _clock.UtcNow, token);
            if (current.Count == 0)
            {
                throw NotActive();
            }

            foreach (var subscription in current)
            {
                subscription.Status = UserSubscriptionStatus.Cancelled;
                _audit.Record(AuditActions.AdminSubscriptionCancelled, actor, AuditResults.Success, SubscriptionEntity, subscription.SubscriptionId,
                    $"reason={reason}; userId={userId}; planId={subscription.PlanId}");
            }

            return 0;
        }, ct: ct));

        return await BuildOwnerDtoAsync(user, ct);
    }

    // ---- Helpers

    private async Task<AdminPlanDto> GetPlanDtoAsync(int planId, CancellationToken ct)
        => ToDto(await _billing.GetPlanAsync(planId, _clock.UtcNow, ct) ?? throw new NotFoundException("The plan was not found."));

    private async Task<AdminBillingUserRow> RequireOwnerAsync(int userId, CancellationToken ct)
    {
        var user = await _billing.GetUserAsync(userId, ct) ?? throw new NotFoundException("The user was not found.");
        return user.IsOwner
            ? user
            : throw new BusinessRuleException("The user is not an Owner.", "TARGET_NOT_OWNER");
    }

    private async Task<AdminOwnerSubscriptionDto> BuildOwnerDtoAsync(AdminBillingUserRow user, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        var plan = await _limits.GetEffectivePlanAsync(user.UserId, ct);
        var vaultCount = await _subscriptions.CountOpenVaultsAsync(user.UserId, ct);
        var storage = await _documents.SumSizeByUploaderAsync(user.UserId, ct);
        var history = (await _billing.ListUserSubscriptionsAsync(user.UserId, ct)).Select(r => ToDto(r, now)).ToList();
        var current = new MySubscriptionDto(plan.PlanId, plan.Name, plan.IsFree, plan.MaxVaults, plan.MaxStorageBytes,
            plan.StartDate, plan.EndDate, new PlanUsageDto(vaultCount, storage));
        return new AdminOwnerSubscriptionDto(user.UserId, user.Email, user.FullName, current, history);
    }

    private static string NormalizeName(string? name)
    {
        var trimmed = name?.Trim() ?? string.Empty;
        if (trimmed.Length is < 1 or > 100)
        {
            throw Invalid("name", "Name is required (1 to 100 characters).");
        }

        return trimmed;
    }

    private static void ValidatePlanShape(decimal price, int durationDays, int maxVaults, long maxStorageBytes)
    {
        if (price < 0)
        {
            throw Invalid("price", "Price must not be negative.");
        }

        if (price > 0 && durationDays <= 0)
        {
            throw Invalid("durationDays", "A paid plan needs a duration above 0 days.");
        }

        if (maxVaults <= 0)
        {
            throw Invalid("maxVaults", "Max vaults must be above 0.");
        }

        if (maxStorageBytes <= 0)
        {
            throw Invalid("maxStorageBytes", "Max storage must be above 0 bytes.");
        }
    }

    private static string RequireReason(string? reason)
    {
        var trimmed = reason?.Trim() ?? string.Empty;
        if (trimmed.Length is < 1 or > 500)
        {
            throw Invalid("reason", "Reason is required (1 to 500 characters).");
        }

        return trimmed;
    }

    private static ValidationException Invalid(string field, string message)
        => new("One or more validation errors occurred.", new Dictionary<string, string[]> { [field] = [message] });

    private static BusinessRuleException NotActive()
        => new("The owner has no active paid subscription.", "SUBSCRIPTION_NOT_ACTIVE");

    private static (DateTime? From, DateTime? To) NormalizeRange(DateTime? from, DateTime? to)
    {
        var fromUtc = ToUtc(from);
        var toUtc = ToUtc(to);
        if (fromUtc > toUtc)
        {
            throw Invalid("from", "Start timestamp must not exceed end timestamp.");
        }

        return (fromUtc, toUtc);
    }

    private static DateTime? ToUtc(DateTime? value)
        => value is null ? null : value.Value.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(value.Value, DateTimeKind.Utc)
            : value.Value.ToUniversalTime();

    private static string Fmt(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private static void Track<T>(List<string> changes, string field, T before, T after)
    {
        if (!EqualityComparer<T>.Default.Equals(before, after))
        {
            changes.Add($"{field}: {before} -> {after}");
        }
    }

    private static AdminPlanDto ToDto(AdminPlanRow r)
        => new(r.PlanId, r.PlanName, r.Price, r.DurationDays, r.MaxVaults, r.MaxStorageBytes, r.IsActive, r.Price <= 0,
            r.ActiveSubscribers, r.CreatedAt, r.UpdatedAt);

    private static AdminPaymentDto ToDto(AdminPaymentRow r)
        => new(r.TransactionId, r.UserId, r.UserEmail, r.UserFullName, r.PlanId, r.PlanName, r.Amount, r.Status.ToString(),
            r.TransactionCode, r.ProviderTransactionNo, r.BankCode, r.ResponseCode, r.TransactionStatus,
            r.Status == PaymentStatus.Failed ? VnPayResponseCodes.Describe(r.ResponseCode) : null,
            r.ConfirmedBy?.ToString(), r.CreatedAt, r.PaidAt);

    private static AdminSubscriptionDto ToDto(AdminSubscriptionRow r, DateTime now)
    {
        var status = r.Status == UserSubscriptionStatus.Active && r.EndDate <= now ? UserSubscriptionStatus.Expired : r.Status;
        return new AdminSubscriptionDto(r.SubscriptionId, r.UserId, r.UserEmail, r.UserFullName, r.PlanId, r.PlanName,
            status.ToString(), r.StartDate, r.EndDate, r.CreatedAt, r.Source.ToString());
    }
}
