using System.Data;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.DTOs.Admin;
using DigitalVault.BLL.DTOs.Common;
using DigitalVault.BLL.DTOs.Handover;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Mapping;
using DigitalVault.BLL.Rules;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.BLL.Services.Handover;
using DigitalVault.BLL.Workflow;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.Extensions.Options;

namespace DigitalVault.BLL.Services.Admin;

public sealed class AdminHandoverService : IAdminHandoverService
{
    public const string InvalidStateCode = "HANDOVER_INVALID_STATE";
    public const string NoReplacementVerifierCode = "NO_ELIGIBLE_LEGAL_VERIFIER";

    private readonly IAdminHandoverRepository _adminHandover;
    private readonly IHandoverRequestRepository _handoverRequests;
    private readonly IExecutorAssignmentRepository _assignments;
    private readonly ILegalVerificationRepository _legalVerifications;
    private readonly IExecutorSelectionService _executorSelection;
    private readonly INotificationService _notifications;
    private readonly IAuditService _audit;
    private readonly ITransactionManager _tx;
    private readonly IEmailDispatcher _emailDispatcher;
    private readonly ICurrentUser _currentUser;
    private readonly IRandomProvider _random;
    private readonly IClock _clock;
    private readonly HandoverOptions _handoverOptions;
    private readonly IHandoverRealtimeNotifier _realtime;
    private readonly IRuntimePolicyProvider? _policies;

    public AdminHandoverService(
        IAdminHandoverRepository adminHandover,
        IHandoverRequestRepository handoverRequests,
        IExecutorAssignmentRepository assignments,
        ILegalVerificationRepository legalVerifications,
        IExecutorSelectionService executorSelection,
        INotificationService notifications,
        IAuditService audit,
        ITransactionManager tx,
        IEmailDispatcher emailDispatcher,
        ICurrentUser currentUser,
        IRandomProvider random,
        IClock clock,
        IOptions<HandoverOptions> handoverOptions,
        IHandoverRealtimeNotifier? realtime = null,
        IRuntimePolicyProvider? policies = null)
    {
        _adminHandover = adminHandover;
        _handoverRequests = handoverRequests;
        _assignments = assignments;
        _legalVerifications = legalVerifications;
        _executorSelection = executorSelection;
        _notifications = notifications;
        _audit = audit;
        _tx = tx;
        _emailDispatcher = emailDispatcher;
        _currentUser = currentUser;
        _random = random;
        _clock = clock;
        _handoverOptions = handoverOptions.Value;
        _realtime = realtime ?? NullHandoverRealtimeNotifier.Instance;
        _policies = policies;
    }

    public async Task<PagedResult<HandoverCaseSummaryDto>> ListCasesAsync(
        string? status, int page, int pageSize, CancellationToken ct = default)
    {
        HandoverRequestStatus? parsedStatus = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            var trimmed = status.Trim();
            if (int.TryParse(trimmed, out _)
                || !Enum.TryParse<HandoverRequestStatus>(trimmed, ignoreCase: true, out var parsed)
                || !Enum.IsDefined(parsed))
            {
                throw new ValidationException(
                    "One or more validation errors occurred.",
                    new Dictionary<string, string[]> { ["status"] = ["Invalid handover case status."] });
            }

            parsedStatus = parsed;
        }

        var safePage = page < 1 ? 1 : page;
        var safeSize = pageSize < 1 ? 20 : pageSize > 100 ? 100 : pageSize;

        var rows = await _adminHandover.ListCasesAsync(parsedStatus, safePage, safeSize, ct);
        var dtos = rows.Items.Select(r => r.ToSummaryDto()).ToList();
        return new PagedResult<HandoverCaseSummaryDto>(dtos, safePage, safeSize, rows.TotalCount);
    }

    public async Task<HandoverCaseDetailDto> GetCaseDetailAsync(int caseId, CancellationToken ct = default)
    {
        var handover = await _adminHandover.GetCaseDetailAsync(caseId, ct)
            ?? throw new NotFoundException("The requested handover case was not found.");

        var casesByAssignmentId = handover.HandoverCases
            .GroupBy(c => c.AssignmentId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(c => c.HandoverId).First());

        // Admin cannot view Owner vault/asset instructions or secret payloads.
        var assets = handover.Vault.DigitalAssets
            .OrderBy(a => a.AssetId)
            .Select(a =>
            {
                var beneficiaries = a.BeneficiaryAssignments
                    .Where(ba => ba.Status == BeneficiaryAssignmentStatus.Active)
                    .OrderBy(ba => ba.AssignmentId)
                    .Select(ba => ba.ToProgressDto(casesByAssignmentId.GetValueOrDefault(ba.AssignmentId)))
                    .ToList();

                return new HandoverAssetProgressDto(
                    a.AssetId,
                    a.AssetName,
                    a.AssetType,
                    a.Description,
                    a.Status.ToString(),
                    HandoverInstructions: null,
                    beneficiaries);
            })
            .ToList();

        var documents = handover.HandoverDocuments
            .OrderBy(d => d.HandoverDocumentId)
            .Select(d => d.ToDto())
            .ToList();

        var reviews = handover.LegalVerifications
            .OrderBy(v => v.Round)
            .Select(v => v.ToSummaryDto())
            .ToList();

        var timeline = handover.StatusHistories
            .OrderBy(h => h.OccurredAt)
            .ThenBy(h => h.HistoryId)
            .Select(h => h.ToTimelineDto(maskVerifierIdentity: false))
            .ToList();

        var (currentVerifierId, currentVerifierName) = handover.LegalVerifications.ResolveCurrentVerifier();

        return new HandoverCaseDetailDto(
            handover.RequestId,
            handover.CaseNumber,
            handover.VaultId,
            handover.Vault.VaultName,
            handover.Vault.Description,
            handover.Vault.OwnerId,
            handover.Vault.Owner?.FullName ?? string.Empty,
            handover.ExecutorId,
            handover.Executor?.FullName,
            handover.RequestType.ToString(),
            handover.Status.ToString(),
            VaultHandoverInstructions: null,
            handover.InitiatedAt,
            handover.ExecutorAcceptDeadline,
            handover.SubmittedAt,
            handover.ReleasedAt,
            handover.CompletedAt,
            handover.DeclinedAt,
            handover.DeclineReason,
            handover.CancelledAt,
            handover.CancelReason,
            handover.ConcurrencyStamp,
            assets,
            documents,
            reviews,
            timeline,
            currentVerifierId,
            currentVerifierName);
    }

    public async Task<HandoverCaseSummaryDto> ReassignExecutorAsync(
        int caseId, AdminReassignExecutorRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actorId = RequireUserId();
        var reason = RequireReason(request.Reason);

        var outcome = await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
        {
            var now = _clock.UtcNow;
            var handover = await _adminHandover.GetCaseForInterventionAsync(caseId, token)
                ?? throw new NotFoundException("The requested handover case was not found.");

            var fromStatus = handover.Status;
            var nextStatus = HandoverStateMachine.EnsureCanTransition(fromStatus, HandoverAction.AdminReassignExecutor);

            var previousExecutorId = handover.ExecutorId;
            var previousExecutorEmail = handover.Executor?.Email;

            var openAssignment = await _assignments.GetOpenByVaultAsync(handover.VaultId, token);
            if (openAssignment is not null)
            {
                openAssignment.Status = ExecutorAssignmentStatus.Replaced;
                openAssignment.EndedAt = now;
                openAssignment.EndReason = TextUtil.TruncateOrNull(reason, 500);
                await _tx.SaveChangesAsync(token);
            }

            var emails = new List<EmailMessage>();
            int newExecutorId;
            string? newExecutorName;
            DateTime? newDeadline;

            var policy = await GetHandoverPolicyAsync(token);
            if (request.ExecutorUserId.HasValue)
            {
                var snapshot = await _assignments.GetCandidateSnapshotAsync(
                    request.ExecutorUserId.Value, handover.VaultId, now, token);
                ExecutorEligibilityRules.EnsureEligible(snapshot, policy.ExecutorMaxActiveCases, now);

                newDeadline = now.AddDays(policy.ExecutorAcceptSlaDays);
                var assignment = new ExecutorAssignment
                {
                    VaultId = handover.VaultId,
                    ExecutorId = snapshot!.UserId,
                    Status = ExecutorAssignmentStatus.Pending,
                    AssignmentMethod = ExecutorAssignmentMethod.AdminReassigned,
                    AssignedByUserId = actorId,
                    AssignedAt = now,
                    AcceptDeadline = newDeadline,
                };
                _assignments.Add(assignment);
                await _tx.SaveChangesAsync(token);

                newExecutorId = snapshot.UserId;
                newExecutorName = snapshot.FullName;

                var assignMsg = $"You have been assigned by an administrator as executor for vault '{handover.Vault.VaultName}'. Please review and respond by {newDeadline:yyyy-MM-dd}.";
                _notifications.AddInApp(
                    newExecutorId,
                    "ExecutorAssigned",
                    "New executor assignment",
                    assignMsg,
                    "ExecutorAssignment",
                    assignment.ExecutorAssignmentId);

                if (!string.IsNullOrWhiteSpace(snapshot.Email))
                {
                    emails.Add(_notifications.CreateEmail(
                        snapshot.Email,
                        $"DigitalVault executor assignment for '{handover.Vault.VaultName}'",
                        assignMsg));
                }
            }
            else
            {
                var (assignment, selectionEmails) = await _executorSelection.AssignRandomInTransactionAsync(
                    handover.VaultId, "AdminReassigned", actorId, token);
                emails.AddRange(selectionEmails);
                newExecutorId = assignment.ExecutorId;
                newExecutorName = assignment.Executor?.FullName
                    ?? (await _assignments.GetCandidateSnapshotAsync(newExecutorId, handover.VaultId, now, token))?.FullName;
                newDeadline = assignment.AcceptDeadline ?? now.AddDays(policy.ExecutorAcceptSlaDays);
            }

            handover.Status = nextStatus;
            handover.ExecutorId = newExecutorId;
            handover.ExecutorAcceptDeadline = newDeadline;

            _handoverRequests.AddStatusHistory(new HandoverStatusHistory
            {
                RequestId = handover.RequestId,
                FromStatus = fromStatus,
                ToStatus = nextStatus,
                Action = nameof(HandoverAction.AdminReassignExecutor),
                ActorUserId = actorId,
                ActorRole = RoleNames.Admin,
                Reason = reason,
                OccurredAt = now,
            });

            _audit.Record(AuditActions.AdminCaseReassigned, actorId, AuditResults.Success, "HandoverRequest", handover.RequestId);
            _audit.Record(AuditActions.ExecutorReassigned, actorId, AuditResults.Success, "HandoverRequest", handover.RequestId);

            if (previousExecutorId.HasValue && previousExecutorId.Value != newExecutorId)
            {
                var prevMsg = $"Your assignment for handover case {handover.CaseNumber} (vault '{handover.Vault.VaultName}') was reassigned by an administrator.";
                _notifications.AddInApp(
                    previousExecutorId.Value,
                    "ExecutorReassigned",
                    "Handover case reassigned",
                    prevMsg,
                    "HandoverRequest",
                    handover.RequestId);

                if (!string.IsNullOrWhiteSpace(previousExecutorEmail))
                {
                    emails.Add(_notifications.CreateEmail(
                        previousExecutorEmail,
                        $"Handover case {handover.CaseNumber} reassigned",
                        prevMsg));
                }
            }

            var ownerMsg = $"An administrator reassigned the executor for handover case {handover.CaseNumber} on vault '{handover.Vault.VaultName}'.";
            _notifications.AddInApp(
                handover.Vault.OwnerId,
                "HandoverExecutorReassigned",
                "Handover executor reassigned",
                ownerMsg,
                "HandoverRequest",
                handover.RequestId);

            if (!string.IsNullOrWhiteSpace(handover.Vault.Owner?.Email))
            {
                emails.Add(_notifications.CreateEmail(
                    handover.Vault.Owner.Email,
                    $"Handover case {handover.CaseNumber} executor reassigned",
                    ownerMsg));
            }

            await _tx.SaveChangesAsync(token);
            return (Dto: handover.ToSummaryDto(executorName: newExecutorName), Emails: emails);
        }, IsolationLevel.Serializable, ct));

        EnqueueEmails(outcome.Emails);
        await _realtime.NotifyCaseStatusChangedAsync(outcome.Dto.CaseId, outcome.Dto.Status, outcome.Dto.Version, ct);
        return outcome.Dto;
    }

    public async Task<HandoverCaseSummaryDto> ReassignVerifierAsync(
        int caseId, AdminReassignVerifierRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actorId = RequireUserId();
        var reason = RequireReason(request.Reason);

        var outcome = await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
        {
            var now = _clock.UtcNow;
            var handover = await _adminHandover.GetCaseForInterventionAsync(caseId, token)
                ?? throw new NotFoundException("The requested handover case was not found.");

            if (handover.Status != HandoverRequestStatus.Pending_Legal)
            {
                throw new ConflictException(
                    $"Cannot reassign legal verifier while handover case is in status '{handover.Status}'.",
                    InvalidStateCode);
            }

            var currentPending = handover.LegalVerifications.FirstOrDefault(v => v.Status == LegalVerificationStatus.Pending)
                ?? throw new ConflictException(
                    "There is no pending legal verification to reassign for this case.",
                    InvalidStateCode);

            var policy = await GetHandoverPolicyAsync(token);
            var candidates = await _legalVerifications.GetEligibleCandidatesAsync(
                handover.VaultId, policy.LegalMaxActiveCases, now, token);

            var replacementPool = candidates
                .Where(c => c.UserId != currentPending.VerifierId)
                .ToList();

            if (replacementPool.Count == 0)
            {
                throw new BusinessRuleException(
                    "No other eligible legal verifier is currently available.",
                    NoReplacementVerifierCode);
            }

            var selected = replacementPool[_random.NextInt(0, replacementPool.Count)];
            LegalVerifierEligibilityRules.EnsureEligible(selected, policy.LegalMaxActiveCases, now);

            var previousVerifierId = currentPending.VerifierId;
            var previousVerifierEmail = currentPending.Verifier?.Email;

            currentPending.VerifierId = selected.UserId;
            currentPending.AssignmentMethod = VerifierAssignmentMethod.AdminReassigned;
            currentPending.AssignedByUserId = actorId;
            currentPending.CandidatePoolSize = null;
            currentPending.SubmittedAt = now;

            _handoverRequests.AddStatusHistory(new HandoverStatusHistory
            {
                RequestId = handover.RequestId,
                FromStatus = handover.Status,
                ToStatus = handover.Status,
                Action = "AdminReassignVerifier",
                ActorUserId = actorId,
                ActorRole = RoleNames.Admin,
                Reason = reason,
                OccurredAt = now,
            });

            _audit.Record(AuditActions.AdminCaseReassigned, actorId, AuditResults.Success, "HandoverRequest", handover.RequestId);
            _audit.Record(AuditActions.LegalVerifierReassigned, actorId, AuditResults.Success, "LegalVerification", currentPending.VerificationId);

            var emails = new List<EmailMessage>();
            var newMsg = $"Handover case {handover.CaseNumber} for vault '{handover.Vault.VaultName}' has been reassigned to you for legal verification.";
            _notifications.AddInApp(
                selected.UserId,
                "LegalVerificationAssigned",
                "Handover case assigned for legal verification",
                newMsg,
                "HandoverRequest",
                handover.RequestId);

            if (!string.IsNullOrWhiteSpace(selected.Email))
            {
                emails.Add(_notifications.CreateEmail(
                    selected.Email,
                    $"Handover case {handover.CaseNumber} assigned for legal review",
                    newMsg));
            }

            var prevMsg = $"Your legal verification assignment for handover case {handover.CaseNumber} has been reassigned by an administrator.";
            _notifications.AddInApp(
                previousVerifierId,
                "LegalVerifierReassigned",
                "Legal verification reassigned",
                prevMsg,
                "HandoverRequest",
                handover.RequestId);

            if (!string.IsNullOrWhiteSpace(previousVerifierEmail))
            {
                emails.Add(_notifications.CreateEmail(
                    previousVerifierEmail,
                    $"Handover case {handover.CaseNumber} reassigned",
                    prevMsg));
            }

            await _tx.SaveChangesAsync(token);
            return (Dto: handover.ToSummaryDto(), Emails: emails);
        }, IsolationLevel.Serializable, ct));

        EnqueueEmails(outcome.Emails);
        return outcome.Dto;
    }

    public async Task<HandoverCaseSummaryDto> CancelCaseAsync(
        int caseId, AdminCancelCaseRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actorId = RequireUserId();
        var reason = RequireReason(request.Reason);

        var outcome = await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
        {
            var now = _clock.UtcNow;
            var handover = await _adminHandover.GetCaseForInterventionAsync(caseId, token)
                ?? throw new NotFoundException("The requested handover case was not found.");

            var fromStatus = handover.Status;
            var nextStatus = HandoverStateMachine.EnsureCanTransition(fromStatus, HandoverAction.AdminCancel);

            handover.Status = nextStatus;
            handover.CancelledAt = now;
            handover.CancelledByUserId = actorId;
            handover.CancelReason = reason;

            if (handover.Vault.Status != VaultStatus.Closed)
            {
                handover.Vault.Status = VaultStatus.Active;
            }

            var revokedBeneficiaries = new List<User>();
            foreach (var grant in handover.HandoverCases)
            {
                if (grant.Status is HandoverCaseStatus.Pending or HandoverCaseStatus.In_Progress)
                {
                    grant.Status = HandoverCaseStatus.Cancelled;
                    grant.RevokedAt = now;
                    if (grant.Assignment?.Beneficiary is not null)
                    {
                        revokedBeneficiaries.Add(grant.Assignment.Beneficiary);
                    }
                }
            }

            _handoverRequests.AddStatusHistory(new HandoverStatusHistory
            {
                RequestId = handover.RequestId,
                FromStatus = fromStatus,
                ToStatus = nextStatus,
                Action = nameof(HandoverAction.AdminCancel),
                ActorUserId = actorId,
                ActorRole = RoleNames.Admin,
                Reason = reason,
                OccurredAt = now,
            });

            _audit.Record(AuditActions.AdminCaseCancelled, actorId, AuditResults.Success, "HandoverRequest", handover.RequestId);
            _audit.Record(AuditActions.HandoverCancelled, actorId, AuditResults.Success, "HandoverRequest", handover.RequestId);

            var emails = new List<EmailMessage>();
            var ownerMsg = $"Handover case {handover.CaseNumber} for vault '{handover.Vault.VaultName}' was cancelled by an administrator.";
            _notifications.AddInApp(
                handover.Vault.OwnerId,
                "HandoverCancelled",
                "Handover case cancelled by administrator",
                ownerMsg,
                "HandoverRequest",
                handover.RequestId);

            if (!string.IsNullOrWhiteSpace(handover.Vault.Owner?.Email))
            {
                emails.Add(_notifications.CreateEmail(
                    handover.Vault.Owner.Email,
                    $"Handover case {handover.CaseNumber} cancelled",
                    ownerMsg));
            }

            if (handover.ExecutorId.HasValue)
            {
                _notifications.AddInApp(
                    handover.ExecutorId.Value,
                    "HandoverCancelled",
                    "Handover case cancelled",
                    ownerMsg,
                    "HandoverRequest",
                    handover.RequestId);

                if (!string.IsNullOrWhiteSpace(handover.Executor?.Email))
                {
                    emails.Add(_notifications.CreateEmail(
                        handover.Executor.Email,
                        $"Handover case {handover.CaseNumber} cancelled",
                        ownerMsg));
                }
            }

            var pendingVerifier = handover.LegalVerifications.FirstOrDefault(v => v.Status == LegalVerificationStatus.Pending);
            if (pendingVerifier is not null)
            {
                _notifications.AddInApp(
                    pendingVerifier.VerifierId,
                    "HandoverCancelled",
                    "Handover case cancelled",
                    ownerMsg,
                    "HandoverRequest",
                    handover.RequestId);
            }

            foreach (var ben in revokedBeneficiaries.DistinctBy(u => u.UserId))
            {
                var benMsg = $"Access grants under handover case {handover.CaseNumber} for vault '{handover.Vault.VaultName}' were cancelled by an administrator.";
                _notifications.AddInApp(
                    ben.UserId,
                    "InheritanceRevoked",
                    "Inheritance access revoked",
                    benMsg,
                    "HandoverRequest",
                    handover.RequestId);

                if (!string.IsNullOrWhiteSpace(ben.Email))
                {
                    emails.Add(_notifications.CreateEmail(
                        ben.Email,
                        $"Inheritance access cancelled for vault '{handover.Vault.VaultName}'",
                        benMsg));
                }
            }

            await _tx.SaveChangesAsync(token);
            return (Dto: handover.ToSummaryDto(), Emails: emails);
        }, IsolationLevel.Serializable, ct));

        EnqueueEmails(outcome.Emails);
        await _realtime.NotifyCaseStatusChangedAsync(outcome.Dto.CaseId, outcome.Dto.Status, outcome.Dto.Version, ct);
        return outcome.Dto;
    }

    private Task<EffectiveHandoverPolicy> GetHandoverPolicyAsync(CancellationToken ct)
        => _policies is not null
            ? _policies.GetHandoverPolicyAsync(ct)
            : Task.FromResult(new EffectiveHandoverPolicy(
                _handoverOptions.ExecutorAcceptSlaDays,
                _handoverOptions.ExecutorMaxActiveCases,
                _handoverOptions.LegalMaxActiveCases,
                _handoverOptions.CoolingOffHours));

    private int RequireUserId()
        => _currentUser.UserId ?? throw new ForbiddenException("Authenticated user context is missing.");

    private static string RequireReason(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new ValidationException(
                "One or more validation errors occurred.",
                new Dictionary<string, string[]> { ["reason"] = ["Reason is required."] });
        }

        return TextUtil.Truncate(raw.Trim(), 1000);
    }

    private void EnqueueEmails(IReadOnlyList<EmailMessage> emails)
    {
        foreach (var email in emails)
        {
            _emailDispatcher.Enqueue(email);
        }
    }
}
