using System.Data;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Rules;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.BLL.Workflow;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.Extensions.Options;

namespace DigitalVault.BLL.Services.Handover;

public sealed class ProofOfLifeMonitorService : IProofOfLifeMonitorService
{
    private const int BatchSize = 50;

    private readonly IProofOfLifeRepository _proofOfLife;
    private readonly IVaultRepository _vaults;
    private readonly IHandoverRequestRepository _handoverRequests;
    private readonly IExecutorAssignmentRepository _assignments;
    private readonly IInvitationRepository _invitations;
    private readonly IUserRepository _users;
    private readonly IExecutorSelectionService _selection;
    private readonly INotificationService _notifications;
    private readonly IAuditService _audit;
    private readonly ITransactionManager _tx;
    private readonly IEmailDispatcher _emailDispatcher;
    private readonly IRandomProvider _random;
    private readonly IClock _clock;
    private readonly HandoverOptions _handoverOptions;
    private readonly ProofOfLifeOptions _polOptions;
    private readonly IHandoverRealtimeNotifier _realtime;
    private readonly IRuntimePolicyProvider? _policies;

    public ProofOfLifeMonitorService(
        IProofOfLifeRepository proofOfLife,
        IVaultRepository vaults,
        IHandoverRequestRepository handoverRequests,
        IExecutorAssignmentRepository assignments,
        IInvitationRepository invitations,
        IUserRepository users,
        IExecutorSelectionService selection,
        INotificationService notifications,
        IAuditService audit,
        ITransactionManager tx,
        IEmailDispatcher emailDispatcher,
        IRandomProvider random,
        IClock clock,
        IOptions<HandoverOptions> handoverOptions,
        IOptions<ProofOfLifeOptions> polOptions,
        IHandoverRealtimeNotifier? realtime = null,
        IRuntimePolicyProvider? policies = null)
    {
        _proofOfLife = proofOfLife;
        _vaults = vaults;
        _handoverRequests = handoverRequests;
        _assignments = assignments;
        _invitations = invitations;
        _users = users;
        _selection = selection;
        _notifications = notifications;
        _audit = audit;
        _tx = tx;
        _emailDispatcher = emailDispatcher;
        _random = random;
        _clock = clock;
        _handoverOptions = handoverOptions.Value;
        _polOptions = polOptions.Value;
        _realtime = realtime ?? NullHandoverRealtimeNotifier.Instance;
        _policies = policies;
    }

    public async Task<int> ProcessDueAsync(CancellationToken ct = default)
    {
        var now = _clock.UtcNow;
        var processed = 0;

        var polPolicy = _policies is not null
            ? await _policies.GetProofOfLifePolicyAsync(ct)
            : new EffectiveProofOfLifePolicy(
                _polOptions.DefaultFrequencyDays,
                _polOptions.DefaultGracePeriodDays,
                _polOptions.ReminderBeforeDays,
                _polOptions.ReminderCooldownHours);

        // 1. Trigger overdue records whose grace period has elapsed first.
        var overdue = await _proofOfLife.GetOverdueForTriggerAsync(now, BatchSize, ct);
        foreach (var candidate in overdue)
        {
            var outcome = await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(
                token => TriggerUserAsync(candidate.UserId, now, token),
                IsolationLevel.Serializable,
                ct));

            if (outcome.Processed)
            {
                processed++;
                EnqueueEmails(outcome.Emails);
                foreach (var opened in outcome.OpenedCases)
                {
                    await _realtime.NotifyCaseStatusChangedAsync(opened.CaseId, opened.Status, opened.Version, ct);
                }
            }
        }

        // 2. Move Active records past NextPingDue (but still in grace period) to Warning.
        var warnings = await _proofOfLife.GetDueForWarningAsync(now, BatchSize, ct);
        foreach (var candidate in warnings)
        {
            var outcome = await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(
                token => WarnUserAsync(candidate.UserId, now, token),
                IsolationLevel.ReadCommitted,
                ct));

            if (outcome.Processed)
            {
                processed++;
                EnqueueEmails(outcome.Emails);
            }
        }

        // 3. Send upcoming reminders for Active records within ReminderBeforeDays (respecting cooldown).
        var reminderCutoff = now.AddDays(polPolicy.ReminderBeforeDays);
        var cooldownCutoff = now.AddHours(-polPolicy.ReminderCooldownHours);
        var reminders = await _proofOfLife.GetDueForReminderAsync(reminderCutoff, cooldownCutoff, BatchSize, ct);
        foreach (var candidate in reminders)
        {
            var outcome = await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(
                token => RemindUserAsync(candidate.UserId, now, reminderCutoff, cooldownCutoff, token),
                IsolationLevel.ReadCommitted,
                ct));

            if (outcome.Processed)
            {
                processed++;
                EnqueueEmails(outcome.Emails);
            }
        }

        // 4. Owners with an Active vault but no schedule yet get one that starts now. Done last so a failure here cannot skip the
        // steps above, and a freshly created row is never picked up by them in the same run.
        var missing = await _proofOfLife.GetOwnerIdsWithActiveVaultAndNoRowAsync(BatchSize, ct);
        foreach (var ownerId in missing)
        {
            if (await CreateMissingRowAsync(ownerId, polPolicy, now, ct))
            {
                processed++;
            }
        }

        return processed;
    }

    private async Task<bool> CreateMissingRowAsync(int ownerId, EffectiveProofOfLifePolicy policy, DateTime now, CancellationToken ct)
    {
        try
        {
            return await _tx.ExecuteAsync(async token =>
            {
                if (await _proofOfLife.GetAsync(ownerId, token) is not null)
                {
                    return false;
                }

                _proofOfLife.Add(Owner.ProofOfLifeService.NewRow(
                    ownerId, policy.DefaultFrequencyDays, policy.DefaultGracePeriodDays, now));
                return true;
            }, IsolationLevel.ReadCommitted, ct);
        }
        catch (ConflictException ex) when (ex.Code == "DUPLICATE_DATA")
        {
            return false; // the owner (or another run) created the row in the meantime: nothing left to do
        }
    }

    private async Task<(bool Processed, List<(int CaseId, string Status, Guid Version)> OpenedCases, List<EmailMessage> Emails)> TriggerUserAsync(
        int userId, DateTime now, CancellationToken ct)
    {
        var pol = await _proofOfLife.GetByUserIdAsync(userId, ct);
        if (pol is null
            || pol.Status is not (ProofOfLifeStatus.Active or ProofOfLifeStatus.Warning)
            || pol.NextPingDue.AddDays(pol.GracePeriodDays) > now)
        {
            return (false, [], []);
        }

        pol.Status = ProofOfLifeStatus.Triggered;
        pol.MissedCount++;
        _audit.Record(AuditActions.ProofOfLifeTriggered, pol.UserId, AuditResults.Success, "ProofOfLife", pol.CheckId);

        var emails = new List<EmailMessage>();
        var openedCases = new List<(int CaseId, string Status, Guid Version)>();
        var activeVaults = await _vaults.GetActiveVaultsByOwnerAsync(pol.UserId, ct);

        foreach (var vault in activeVaults)
        {
            if (await _handoverRequests.HasOpenForVaultAsync(vault.VaultId, ct))
            {
                continue;
            }

            // A case is opening: an invitation that is still waiting for an answer no longer makes sense.
            var pendingInvitation = await _invitations.GetPendingForUpdateAsync(vault.VaultId, InvitationType.Executor, ct);
            if (pendingInvitation is not null)
            {
                pendingInvitation.Status = InvitationStatus.Revoked;
                pendingInvitation.RespondedAt = now;
                _audit.Record(AuditActions.InvitationRevoked, null, AuditResults.Success, "Invitation", pendingInvitation.InvitationId);
            }

            var (executorId, executorEmail, wasRandomlyAssigned, selectionEmails) = await ResolveExecutorForVaultAsync(vault.VaultId, now, ct);
            emails.AddRange(selectionEmails);

            var caseNumber = await GenerateUniqueCaseNumberAsync(now, ct);
            var initialStatus = HandoverStateMachine.EnsureCanOpen(HandoverAction.OpenPendingExecutor);

            var acceptSlaDays = _policies is not null
                ? (await _policies.GetHandoverPolicyAsync(ct)).ExecutorAcceptSlaDays
                : _handoverOptions.ExecutorAcceptSlaDays;
            var request = new HandoverRequest
            {
                VaultId = vault.VaultId,
                Vault = vault,
                ExecutorId = executorId,
                CaseNumber = caseNumber,
                OpenedByUserId = null,
                RequestType = HandoverRequestType.DeadManSwitch,
                Status = initialStatus,
                InitiatedAt = now,
                ExecutorAcceptDeadline = executorId.HasValue ? now.AddDays(acceptSlaDays) : null,
            };

            _handoverRequests.Add(request);
            vault.Status = VaultStatus.UnderHandover;
            await _tx.SaveChangesAsync(ct);
            openedCases.Add((request.RequestId, request.Status.ToString(), request.ConcurrencyStamp));

            _handoverRequests.AddStatusHistory(new HandoverStatusHistory
            {
                RequestId = request.RequestId,
                FromStatus = null,
                ToStatus = initialStatus,
                Action = nameof(HandoverAction.OpenPendingExecutor),
                ActorUserId = null,
                ActorRole = "System",
                Reason = "Proof-of-life grace period expired.",
                OccurredAt = now,
            });

            _audit.Record(AuditActions.HandoverOpened, null, AuditResults.Success, "HandoverRequest", request.RequestId);

            // Notify Owner (in-app + email) so they can halt the case if alive.
            _notifications.AddInApp(
                pol.UserId,
                "HandoverOpened",
                "Handover case initiated",
                $"A handover case ({request.CaseNumber}) was opened for your vault '{vault.VaultName}' because your proof-of-life grace period expired. If you are safe, please log in and halt the case immediately.",
                "HandoverRequest",
                request.RequestId);

            if (!string.IsNullOrWhiteSpace(pol.User?.Email))
            {
                emails.Add(_notifications.CreateEmail(
                    pol.User.Email,
                    $"Urgent: Handover case {request.CaseNumber} opened",
                    $"A handover case ({request.CaseNumber}) was opened for your DigitalVault '{vault.VaultName}' because your proof-of-life grace period expired. If this is a false trigger, log in immediately and halt the case."));
            }

            // Notify assigned Executor (in-app + email). Beneficiary is NOT notified at this stage.
            if (executorId.HasValue)
            {
                _notifications.AddInApp(
                    executorId.Value,
                    "HandoverOpened",
                    "Handover case awaiting acceptance",
                    $"Handover case {request.CaseNumber} has been opened for vault '{vault.VaultName}' due to proof-of-life expiration. Please accept or decline before {request.ExecutorAcceptDeadline:yyyy-MM-dd}.",
                    "HandoverRequest",
                    request.RequestId);

                // When randomly assigned here, ExecutorSelectionService already sent the assignment invitation email.
                if (!wasRandomlyAssigned)
                {
                    if (string.IsNullOrWhiteSpace(executorEmail))
                    {
                        executorEmail = (await _users.GetByIdWithRolesAsync(executorId.Value, ct))?.Email;
                    }

                    if (!string.IsNullOrWhiteSpace(executorEmail))
                    {
                        emails.Add(_notifications.CreateEmail(
                            executorEmail,
                            $"Handover case {request.CaseNumber} requires your response",
                            $"A handover case ({request.CaseNumber}) was opened for vault '{vault.VaultName}' because proof-of-life expired. Please log in to DigitalVault to accept or decline before {request.ExecutorAcceptDeadline:yyyy-MM-dd}."));
                    }
                }
            }
        }

        return (true, openedCases, emails);
    }

    private async Task<(int? ExecutorId, string? ExecutorEmail, bool WasRandomlyAssigned, IReadOnlyList<EmailMessage> Emails)> ResolveExecutorForVaultAsync(
        int vaultId, DateTime now, CancellationToken ct)
    {
        var openAssignment = await _assignments.GetOpenByVaultAsync(vaultId, ct);
        if (openAssignment is not null)
        {
            if (openAssignment.Status == ExecutorAssignmentStatus.Active)
            {
                var snapshot = await _assignments.GetCandidateSnapshotAsync(openAssignment.ExecutorId, vaultId, now, ct);
                var adjusted = snapshot is not null && snapshot.HasOpenAssignmentOnVault && snapshot.OpenAssignmentCount > 0
                    ? snapshot with { OpenAssignmentCount = snapshot.OpenAssignmentCount - 1 }
                    : snapshot;

                var executorCap = _policies is not null
                    ? (await _policies.GetHandoverPolicyAsync(ct)).ExecutorMaxActiveCases
                    : _handoverOptions.ExecutorMaxActiveCases;
                if (ExecutorEligibilityRules.Evaluate(adjusted, executorCap, now, EligibilityMode.ExistingHolder).IsEligible)
                {
                    return (openAssignment.ExecutorId, openAssignment.Executor?.Email, false, []);
                }
            }

            var wasPending = openAssignment.Status == ExecutorAssignmentStatus.Pending;
            openAssignment.Status = ExecutorAssignmentStatus.Replaced;
            openAssignment.EndedAt = now;
            openAssignment.EndReason = wasPending
                ? "Replaced when proof-of-life triggered."
                : "Executor no longer eligible when proof-of-life triggered.";
            await _tx.SaveChangesAsync(ct);
        }

        var (randomAssignment, selectionEmails) = await _selection.TryAssignRandomInTransactionAsync(
            vaultId, "ProofOfLifeTriggered", null, ct);

        return (randomAssignment?.ExecutorId, null, true, selectionEmails);
    }

    private async Task<(bool Processed, List<EmailMessage> Emails)> WarnUserAsync(
        int userId, DateTime now, CancellationToken ct)
    {
        var pol = await _proofOfLife.GetByUserIdAsync(userId, ct);
        if (pol is null || pol.Status != ProofOfLifeStatus.Active || pol.NextPingDue > now)
        {
            return (false, []);
        }

        pol.Status = ProofOfLifeStatus.Warning;
        pol.MissedCount++;
        pol.LastReminderSentAt = now;

        _audit.Record(AuditActions.ProofOfLifeWarning, pol.UserId, AuditResults.Success, "ProofOfLife", pol.CheckId);

        var emails = new List<EmailMessage>();
        var title = "Proof-of-Life check overdue";
        var message = $"Your proof-of-life check was due on {pol.NextPingDue:yyyy-MM-dd}. Please confirm within {pol.GracePeriodDays} day(s) to avoid initiating vault handover.";

        if (!string.IsNullOrWhiteSpace(pol.User?.Email))
        {
            emails.Add(_notifications.AddInAppWithEmail(
                pol.UserId,
                pol.User.Email,
                "ProofOfLifeWarning",
                title,
                message,
                "Urgent: DigitalVault Proof-of-Life overdue",
                message,
                "ProofOfLife",
                pol.CheckId));
        }
        else
        {
            _notifications.AddInApp(pol.UserId, "ProofOfLifeWarning", title, message, "ProofOfLife", pol.CheckId);
        }

        return (true, emails);
    }

    private async Task<(bool Processed, List<EmailMessage> Emails)> RemindUserAsync(
        int userId, DateTime now, DateTime reminderCutoff, DateTime cooldownCutoff, CancellationToken ct)
    {
        var pol = await _proofOfLife.GetByUserIdAsync(userId, ct);
        if (pol is null
            || pol.Status != ProofOfLifeStatus.Active
            || pol.NextPingDue > reminderCutoff
            || (pol.LastReminderSentAt is not null && pol.LastReminderSentAt > cooldownCutoff))
        {
            return (false, []);
        }

        pol.LastReminderSentAt = now;
        _audit.Record(AuditActions.ProofOfLifeReminderSent, pol.UserId, AuditResults.Success, "ProofOfLife", pol.CheckId);

        var emails = new List<EmailMessage>();
        var title = "Proof-of-Life check reminder";
        var message = $"Your DigitalVault proof-of-life check is due on {pol.NextPingDue:yyyy-MM-dd}. Please log in and confirm.";

        if (!string.IsNullOrWhiteSpace(pol.User?.Email))
        {
            emails.Add(_notifications.AddInAppWithEmail(
                pol.UserId,
                pol.User.Email,
                "ProofOfLifeReminder",
                title,
                message,
                "DigitalVault Proof-of-Life check reminder",
                message,
                "ProofOfLife",
                pol.CheckId));
        }
        else
        {
            _notifications.AddInApp(pol.UserId, "ProofOfLifeReminder", title, message, "ProofOfLife", pol.CheckId);
        }

        return (true, emails);
    }

    private async Task<string> GenerateUniqueCaseNumberAsync(DateTime now, CancellationToken ct)
    {
        for (var i = 0; i < 8; i++)
        {
            var hex = _random.NextInt(0, 0x1000000).ToString("X6", System.Globalization.CultureInfo.InvariantCulture);
            var candidate = $"HC-{now:yyyy}-{hex}";
            if (!await _handoverRequests.CaseNumberExistsAsync(candidate, ct))
            {
                return candidate;
            }
        }

        return $"HC-{now:yyyy}-{Guid.NewGuid().ToString("N")[..12].ToUpperInvariant()}";
    }

    private void EnqueueEmails(IReadOnlyList<EmailMessage> emails)
    {
        foreach (var email in emails)
        {
            _emailDispatcher.Enqueue(email);
        }
    }
}
