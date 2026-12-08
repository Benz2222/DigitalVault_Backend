using System.Data;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Rules;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.Extensions.Options;

namespace DigitalVault.BLL.Services.Executor;

public sealed class ExecutorSelectionService : IExecutorSelectionService
{
    private readonly IExecutorAssignmentRepository _assignments;
    private readonly IVaultRepository _vaults;
    private readonly INotificationRepository _notificationRepo;
    private readonly INotificationService _notifications;
    private readonly IAuditService _audit;
    private readonly IRandomProvider _random;
    private readonly ITransactionManager _tx;
    private readonly IEmailDispatcher _emailDispatcher;
    private readonly IClock _clock;
    private readonly HandoverOptions _options;
    private readonly IRuntimePolicyProvider? _policies;

    public ExecutorSelectionService(
        IExecutorAssignmentRepository assignments,
        IVaultRepository vaults,
        INotificationRepository notificationRepo,
        INotificationService notifications,
        IAuditService audit,
        IRandomProvider random,
        ITransactionManager tx,
        IEmailDispatcher emailDispatcher,
        IClock clock,
        IOptions<HandoverOptions> options,
        IRuntimePolicyProvider? policies = null)
    {
        _assignments = assignments;
        _vaults = vaults;
        _notificationRepo = notificationRepo;
        _notifications = notifications;
        _audit = audit;
        _random = random;
        _tx = tx;
        _emailDispatcher = emailDispatcher;
        _clock = clock;
        _options = options.Value;
        _policies = policies;
    }

    public async Task<ExecutorAssignment> AssignRandomAsync(
        int vaultId, string trigger, int? actorUserId = null, CancellationToken ct = default)
    {
        if (_tx.HasActiveTransaction)
        {
            var (assignment, _) = await AssignRandomInTransactionAsync(vaultId, trigger, actorUserId, ct);
            return assignment;
        }

        var result = await ConcurrencyRetry.RunAsync(3, _ =>
            _tx.ExecuteAsync(
                token => AssignRandomInTransactionAsync(vaultId, trigger, actorUserId, token),
                IsolationLevel.Serializable,
                ct));

        EnqueueEmails(result.Emails);
        return result.Assignment;
    }

    public async Task<ExecutorAssignment?> TryAssignRandomAsync(
        int vaultId, string trigger, int? actorUserId = null, CancellationToken ct = default)
    {
        if (_tx.HasActiveTransaction)
        {
            var (assignment, _) = await TryAssignRandomInTransactionAsync(vaultId, trigger, actorUserId, ct);
            return assignment;
        }

        var result = await ConcurrencyRetry.RunAsync(3, _ =>
            _tx.ExecuteAsync(
                token => TryAssignRandomInTransactionAsync(vaultId, trigger, actorUserId, token),
                IsolationLevel.Serializable,
                ct));

        EnqueueEmails(result.Emails);
        return result.Assignment;
    }

    public async Task<(ExecutorAssignment Assignment, IReadOnlyList<EmailMessage> Emails)> AssignRandomInTransactionAsync(
        int vaultId, string trigger, int? actorUserId = null, CancellationToken ct = default)
    {
        var (assignment, emails) = await SelectCoreAsync(vaultId, trigger, actorUserId, throwIfEmpty: true, ct);
        return (assignment!, emails);
    }

    public Task<(ExecutorAssignment? Assignment, IReadOnlyList<EmailMessage> Emails)> TryAssignRandomInTransactionAsync(
        int vaultId, string trigger, int? actorUserId = null, CancellationToken ct = default)
        => SelectCoreAsync(vaultId, trigger, actorUserId, throwIfEmpty: false, ct);

    private async Task<(ExecutorAssignment? Assignment, IReadOnlyList<EmailMessage> Emails)> SelectCoreAsync(
        int vaultId, string trigger, int? actorUserId, bool throwIfEmpty, CancellationToken ct)
    {
        var vault = await _vaults.GetByIdWithOwnerAsync(vaultId, ct)
            ?? throw new NotFoundException("The requested vault was not found.");

        var now = _clock.UtcNow;
        var policy = _policies is not null
            ? await _policies.GetHandoverPolicyAsync(ct)
            : new EffectiveHandoverPolicy(
                _options.ExecutorAcceptSlaDays,
                _options.ExecutorMaxActiveCases,
                _options.LegalMaxActiveCases,
                _options.CoolingOffHours);
        var candidates = await _assignments.GetEligibleCandidatesAsync(vaultId, policy.ExecutorMaxActiveCases, now, ct);
        var emails = new List<EmailMessage>();

        if (candidates.Count == 0)
        {
            if (throwIfEmpty)
            {
                throw new BusinessRuleException(
                    "No eligible executor is currently available for this vault.",
                    "NO_ELIGIBLE_EXECUTOR");
            }

            _audit.Record(AuditActions.ExecutorRandomAssignmentFailed, actorUserId, AuditResults.Failure, "Vault", vaultId);

            _notifications.AddInApp(
                vault.OwnerId,
                "ExecutorAssignmentFailed",
                "No eligible executor available",
                $"Automatic executor assignment for vault '{vault.VaultName}' ({trigger}) found no eligible candidates. Please nominate an executor or contact support.",
                "Vault",
                vaultId);

            if (!string.IsNullOrWhiteSpace(vault.Owner?.Email))
            {
                emails.Add(_notifications.CreateEmail(
                    vault.Owner.Email,
                    "Executor assignment requires attention",
                    $"Automatic executor assignment for your vault '{vault.VaultName}' could not find an eligible executor. Please log in to nominate an executor or contact an administrator."));
            }

            var adminIds = await _notificationRepo.GetActiveUserIdsByRoleAsync(RoleNames.Admin, ct);
            if (adminIds.Count > 0)
            {
                _notifications.AddInAppMany(
                    adminIds,
                    "ExecutorAssignmentFailed",
                    "Random executor assignment failed",
                    $"No eligible executor was found for vault #{vaultId} ({trigger}). Manual admin intervention is required.",
                    "Vault",
                    vaultId);
            }

            return (null, emails);
        }

        var index = _random.NextInt(0, candidates.Count);
        var selected = candidates[index];
        ExecutorEligibilityRules.EnsureEligible(selected, policy.ExecutorMaxActiveCases, now);

        var assignment = new ExecutorAssignment
        {
            VaultId = vaultId,
            ExecutorId = selected.UserId,
            Status = ExecutorAssignmentStatus.Pending,
            AssignmentMethod = ExecutorAssignmentMethod.SystemRandom,
            CandidatePoolSize = candidates.Count,
            AssignedByUserId = null,
            AssignedAt = now,
            AcceptDeadline = now.AddDays(policy.ExecutorAcceptSlaDays),
        };

        _assignments.Add(assignment);
        await _tx.SaveChangesAsync(ct);

        _audit.Record(
            AuditActions.ExecutorRandomAssigned,
            actorUserId,
            AuditResults.Success,
            "ExecutorAssignment",
            assignment.ExecutorAssignmentId);

        emails.Add(_notifications.AddInAppWithEmail(
            selected.UserId,
            selected.Email,
            "ExecutorRandomAssigned",
            "New executor assignment",
            $"You have been assigned as executor for vault '{vault.VaultName}'. Please respond by {assignment.AcceptDeadline:yyyy-MM-dd}.",
            "You have a new DigitalVault executor assignment",
            $"You have been randomly assigned as executor for vault '{vault.VaultName}'. Please log in to DigitalVault to accept or decline before {assignment.AcceptDeadline:yyyy-MM-dd}.",
            "ExecutorAssignment",
            assignment.ExecutorAssignmentId));

        _notifications.AddInApp(
            vault.OwnerId,
            "ExecutorRandomAssigned",
            "Executor assigned to vault",
            $"An executor has been assigned to your vault '{vault.VaultName}' and is awaiting acceptance.",
            "Vault",
            vaultId);

        if (!string.IsNullOrWhiteSpace(vault.Owner?.Email))
        {
            emails.Add(_notifications.CreateEmail(
                vault.Owner.Email,
                "An executor has been assigned to your vault",
                $"An eligible executor has been assigned to your vault '{vault.VaultName}' and is awaiting acceptance."));
        }

        return (assignment, emails);
    }

    private void EnqueueEmails(IReadOnlyList<EmailMessage> emails)
    {
        foreach (var email in emails)
        {
            _emailDispatcher.Enqueue(email);
        }
    }
}
