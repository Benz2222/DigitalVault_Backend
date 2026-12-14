using System.Data;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.DTOs.Common;
using DigitalVault.BLL.DTOs.Executor;
using DigitalVault.BLL.DTOs.Invitations;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Mapping;
using DigitalVault.BLL.Rules;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.BLL.Services.Owner;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.Extensions.Options;

namespace DigitalVault.BLL.Services.Executor;

public sealed class ExecutorAssignmentService : IExecutorService
{
    private const int ExpirationBatchSize = 50;

    private readonly IExecutorAssignmentRepository _assignments;
    private readonly IVaultRepository _vaults;
    private readonly IHandoverRequestRepository _handoverRequests;
    private readonly IExecutorSelectionService _selection;
    private readonly IInvitationRepository _invitations;
    private readonly INotificationService _notifications;
    private readonly IAuditService _audit;
    private readonly ITransactionManager _tx;
    private readonly IEmailDispatcher _emailDispatcher;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;
    private readonly HandoverOptions _options;
    private readonly IRuntimePolicyProvider? _policies;

    public ExecutorAssignmentService(
        IExecutorAssignmentRepository assignments,
        IVaultRepository vaults,
        IHandoverRequestRepository handoverRequests,
        IExecutorSelectionService selection,
        IInvitationRepository invitations,
        INotificationService notifications,
        IAuditService audit,
        ITransactionManager tx,
        IEmailDispatcher emailDispatcher,
        ICurrentUser currentUser,
        IClock clock,
        IOptions<HandoverOptions> options,
        IRuntimePolicyProvider? policies = null)
    {
        _assignments = assignments;
        _vaults = vaults;
        _handoverRequests = handoverRequests;
        _selection = selection;
        _invitations = invitations;
        _notifications = notifications;
        _audit = audit;
        _tx = tx;
        _emailDispatcher = emailDispatcher;
        _currentUser = currentUser;
        _clock = clock;
        _options = options.Value;
        _policies = policies;
    }

    public async Task<PagedResult<EligibleExecutorDto>> GetEligibleExecutorsAsync(
        int? vaultId, string? search, int page, int pageSize, CancellationToken ct = default)
    {
        var actorId = RequireUserId();
        PagingRules.Validate(page, pageSize);

        if (vaultId.HasValue)
        {
            _ = await _vaults.GetOwnedAsync(vaultId.Value, actorId, ct)
                ?? throw new NotFoundException("The requested vault was not found.");
        }

        var policy = await GetPolicyAsync(ct);
        var rows = await _assignments.GetEligibleExecutorsPageAsync(
            actorId, vaultId, policy.ExecutorMaxActiveCases, _clock.UtcNow, search, page, pageSize, ct);

        var items = rows.Items.Select(r => new EligibleExecutorDto(r.UserId, r.FullName)).ToList();
        return new PagedResult<EligibleExecutorDto>(items, page, pageSize, rows.TotalCount);
    }

    public async Task<ExecutorAssignmentDto> NominateAsync(
        int vaultId, NominateExecutorRequest request, CancellationToken ct = default)
    {
        var actorId = RequireUserId();

        var outcome = await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
        {
            var now = _clock.UtcNow;
            var vault = await _vaults.GetOwnedWithOwnerAsync(vaultId, actorId, token)
                ?? throw new NotFoundException("The requested vault was not found.");

            EnsureVaultEditableForExecutorChange(vault.Status);
            if (await _handoverRequests.HasOpenForVaultAsync(vaultId, token))
            {
                throw new ConflictException(
                    "Executor cannot be changed while a handover request is open for this vault.",
                    "VAULT_INVALID_STATE");
            }

            var policy = await GetPolicyAsync(token);
            var candidate = await _assignments.GetCandidateSnapshotAsync(request.ExecutorUserId, vaultId, now, token);
            ExecutorEligibilityRules.EnsureEligible(candidate, policy.ExecutorMaxActiveCases, now);

            var pendingInvitation = await _invitations.GetPendingForUpdateAsync(vaultId, InvitationType.Executor, token);
            if (pendingInvitation is not null)
            {
                // Choosing a professional replaces an invitation that is still waiting for an answer.
                pendingInvitation.Status = InvitationStatus.Revoked;
                pendingInvitation.RespondedAt = now;
                _audit.Record(AuditActions.InvitationRevoked, actorId, AuditResults.Success, "Invitation", pendingInvitation.InvitationId);
            }

            var existingOpen = await _assignments.GetOpenByVaultAsync(vaultId, token);
            if (existingOpen is not null)
            {
                existingOpen.Status = ExecutorAssignmentStatus.Revoked;
                existingOpen.EndedAt = now;
                existingOpen.EndReason = "Replaced by new owner nomination.";
                // Must flush the old open row out of the filtered unique index before inserting the new open row.
                await _tx.SaveChangesAsync(token);
            }

            var assignment = new ExecutorAssignment
            {
                VaultId = vaultId,
                ExecutorId = request.ExecutorUserId,
                Status = ExecutorAssignmentStatus.Pending,
                AssignmentMethod = ExecutorAssignmentMethod.OwnerNominated,
                CandidatePoolSize = null,
                AssignedByUserId = actorId,
                AssignedAt = now,
                AcceptDeadline = now.AddDays(policy.ExecutorAcceptSlaDays),
            };

            _assignments.Add(assignment);
            await _tx.SaveChangesAsync(token);

            _audit.Record(
                AuditActions.ExecutorNominated,
                actorId,
                AuditResults.Success,
                "ExecutorAssignment",
                assignment.ExecutorAssignmentId);

            var email = _notifications.AddInAppWithEmail(
                candidate!.UserId,
                candidate.Email,
                "ExecutorNominated",
                "Executor assignment invitation",
                $"You have been nominated as executor for vault '{vault.VaultName}'. Please accept or decline by {assignment.AcceptDeadline:yyyy-MM-dd}.",
                "You have been nominated as a DigitalVault Executor",
                $"You have been nominated as the executor for vault '{vault.VaultName}'. Please log in to DigitalVault to accept or decline before {assignment.AcceptDeadline:yyyy-MM-dd}.",
                "ExecutorAssignment",
                assignment.ExecutorAssignmentId);

            var dto = assignment.ToDto(
                vaultName: vault.VaultName,
                ownerId: vault.OwnerId,
                ownerName: vault.Owner?.FullName,
                executorName: candidate.FullName);

            return (Dto: dto, Email: email);
        }, IsolationLevel.Serializable, ct));

        _emailDispatcher.Enqueue(outcome.Email);
        return outcome.Dto;
    }

    public async Task<VaultExecutorDto> GetVaultExecutorAsync(int vaultId, CancellationToken ct = default)
    {
        var actorId = RequireUserId();
        var vault = await _vaults.GetOwnedWithOwnerAsync(vaultId, actorId, ct)
            ?? throw new NotFoundException("The requested vault was not found.");

        var history = await _assignments.ListByVaultAsync(vaultId, ct);
        return BuildVaultExecutorDto(vault, history, await LoadInvitationsAsync(vaultId, ct));
    }

    public async Task<VaultExecutorDto> RevokeAsync(int vaultId, CancellationToken ct = default)
    {
        var actorId = RequireUserId();

        var outcome = await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
        {
            var now = _clock.UtcNow;
            var vault = await _vaults.GetOwnedWithOwnerAsync(vaultId, actorId, token)
                ?? throw new NotFoundException("The requested vault was not found.");

            EnsureVaultEditableForExecutorChange(vault.Status);
            if (await _handoverRequests.HasOpenForVaultAsync(vaultId, token))
            {
                throw new ConflictException(
                    "Executor cannot be revoked while a handover request is open for this vault.",
                    "VAULT_INVALID_STATE");
            }

            var open = await _assignments.GetOpenByVaultAsync(vaultId, token)
                ?? throw new ConflictException(
                    "The vault does not have an open executor assignment to revoke.",
                    "EXECUTOR_INVALID_STATE");

            open.Status = ExecutorAssignmentStatus.Revoked;
            open.EndedAt = now;
            open.EndReason = "Revoked by vault owner.";
            // Must flush before inserting a replacement assignment on an Active vault.
            await _tx.SaveChangesAsync(token);

            _audit.Record(
                AuditActions.ExecutorRevoked,
                actorId,
                AuditResults.Success,
                "ExecutorAssignment",
                open.ExecutorAssignmentId);

            var emails = new List<EmailMessage>();
            _notifications.AddInApp(
                open.ExecutorId,
                "ExecutorRevoked",
                "Executor assignment revoked",
                $"Your executor assignment for vault '{vault.VaultName}' has been revoked by the vault owner.",
                "ExecutorAssignment",
                open.ExecutorAssignmentId);

            if (!string.IsNullOrWhiteSpace(open.Executor?.Email))
            {
                emails.Add(_notifications.CreateEmail(
                    open.Executor.Email,
                    "DigitalVault executor assignment revoked",
                    $"Your executor assignment for vault '{vault.VaultName}' was revoked by the vault owner."));
            }

            // No automatic replacement: the owner decides whom to invite or choose next.
            AddNoExecutorNotice(vault, $"You revoked the executor of vault '{vault.VaultName}'.", emails, await OwnerCanChooseAsync(vault, token));

            var history = await _assignments.ListByVaultAsync(vaultId, token);
            return (Result: BuildVaultExecutorDto(vault, history, await LoadInvitationsAsync(vaultId, token)), Emails: emails);
        }, IsolationLevel.Serializable, ct));

        EnqueueEmails(outcome.Emails);
        return outcome.Result;
    }

    public async Task<PagedResult<ExecutorAssignmentDto>> GetMyAssignmentsAsync(
        string? status, int page, int pageSize, CancellationToken ct = default)
    {
        var actorId = RequireUserId();
        ExecutorAssignmentStatus? parsedStatus = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!Enum.TryParse<ExecutorAssignmentStatus>(status.Trim(), ignoreCase: true, out var parsed)
                || !Enum.IsDefined(parsed))
            {
                throw new ValidationException(
                    "One or more validation errors occurred.",
                    new Dictionary<string, string[]> { ["status"] = ["Invalid executor assignment status."] });
            }

            parsedStatus = parsed;
        }

        var safePage = page < 1 ? 1 : page;
        var safeSize = pageSize < 1 ? 20 : pageSize > 100 ? 100 : pageSize;

        var (items, totalCount) = await _assignments.ListByExecutorAsync(actorId, parsedStatus, safePage, safeSize, ct);
        var dtos = items.Select(a => a.ToDto()).ToList();
        return new PagedResult<ExecutorAssignmentDto>(dtos, safePage, safeSize, totalCount);
    }

    public async Task<ExecutorAssignmentDto> AcceptAssignmentAsync(int assignmentId, CancellationToken ct = default)
    {
        var actorId = RequireUserId();

        var outcome = await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
        {
            var now = _clock.UtcNow;
            var assignment = await _assignments.GetByIdForExecutorAsync(assignmentId, actorId, token)
                ?? throw new NotFoundException("The requested executor assignment was not found.");

            if (assignment.Vault.Status == VaultStatus.Closed)
            {
                throw new ConflictException(
                    "This vault is closed and the executor assignment is no longer valid.",
                    "VAULT_CLOSED");
            }

            if (assignment.Vault.Status != VaultStatus.Active)
            {
                throw new ConflictException(
                    $"Executor assignment cannot be accepted when the vault is in status '{assignment.Vault.Status}'.",
                    "VAULT_INVALID_STATE");
            }

            if (assignment.Status != ExecutorAssignmentStatus.Pending)
            {
                throw new ConflictException(
                    "Only pending executor assignments can be accepted.",
                    "EXECUTOR_INVALID_STATE");
            }

            if (assignment.AcceptDeadline is not null && assignment.AcceptDeadline <= now)
            {
                throw new ConflictException(
                    "The acceptance deadline for this executor assignment has expired.",
                    "EXECUTOR_ACCEPT_EXPIRED");
            }

            var snapshot = await _assignments.GetCandidateSnapshotAsync(actorId, assignment.VaultId, now, token);
            // Exclude this current Pending slot from the open-assignment count during acceptance re-check.
            var adjusted = snapshot is not null && snapshot.HasOpenAssignmentOnVault && snapshot.OpenAssignmentCount > 0
                ? snapshot with { OpenAssignmentCount = snapshot.OpenAssignmentCount - 1 }
                : snapshot;
            var policy = await GetPolicyAsync(token);
            ExecutorEligibilityRules.EnsureEligible(adjusted, policy.ExecutorMaxActiveCases, now, EligibilityMode.AcceptingNomination);

            assignment.Status = ExecutorAssignmentStatus.Active;
            assignment.RespondedAt = now;

            _audit.Record(
                AuditActions.ExecutorAccepted,
                actorId,
                AuditResults.Success,
                "ExecutorAssignment",
                assignment.ExecutorAssignmentId);

            _notifications.AddInApp(
                assignment.Vault.OwnerId,
                "ExecutorAccepted",
                "Executor accepted assignment",
                $"Your executor has accepted the assignment for vault '{assignment.Vault.VaultName}'.",
                "Vault",
                assignment.VaultId);

            EmailMessage? ownerEmail = null;
            if (!string.IsNullOrWhiteSpace(assignment.Vault.Owner?.Email))
            {
                ownerEmail = _notifications.CreateEmail(
                    assignment.Vault.Owner.Email,
                    "Executor accepted your vault assignment",
                    $"Your executor has accepted the assignment for vault '{assignment.Vault.VaultName}'.");
            }

            return (Dto: assignment.ToDto(), Email: ownerEmail);
        }, IsolationLevel.Serializable, ct));

        if (outcome.Email is not null)
        {
            _emailDispatcher.Enqueue(outcome.Email);
        }

        return outcome.Dto;
    }

    public async Task<ExecutorAssignmentDto> DeclineAssignmentAsync(
        int assignmentId, DeclineAssignmentRequest request, CancellationToken ct = default)
    {
        var actorId = RequireUserId();

        var outcome = await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
        {
            var now = _clock.UtcNow;
            var assignment = await _assignments.GetByIdForExecutorAsync(assignmentId, actorId, token)
                ?? throw new NotFoundException("The requested executor assignment was not found.");

            if (assignment.Vault.Status == VaultStatus.Closed)
            {
                throw new ConflictException(
                    "This vault is closed and the executor assignment is no longer valid.",
                    "VAULT_CLOSED");
            }

            if (assignment.Status != ExecutorAssignmentStatus.Pending)
            {
                throw new ConflictException(
                    "Only pending executor assignments can be declined.",
                    "EXECUTOR_INVALID_STATE");
            }

            assignment.Status = ExecutorAssignmentStatus.Declined;
            assignment.RespondedAt = now;
            assignment.EndedAt = now;
            assignment.EndReason = TextUtil.TruncateOrNull(request.Reason.Trim(), 500);
            // Flush out of the open-assignment filtered unique index before selecting a replacement on an Active vault.
            await _tx.SaveChangesAsync(token);

            _audit.Record(
                AuditActions.ExecutorDeclined,
                actorId,
                AuditResults.Success,
                "ExecutorAssignment",
                assignment.ExecutorAssignmentId);

            var emails = new List<EmailMessage>();
            AddNoExecutorNotice(
                assignment.Vault,
                $"The executor declined the assignment for vault '{assignment.Vault.VaultName}'.",
                emails,
                await OwnerCanChooseAsync(assignment.Vault, token),
                "ExecutorDeclined",
                "Executor declined assignment");

            return (Dto: assignment.ToDto(), Emails: emails);
        }, IsolationLevel.Serializable, ct));

        EnqueueEmails(outcome.Emails);

        return outcome.Dto;
    }

    public async Task<int> ProcessExpiredAssignmentsAsync(CancellationToken ct = default)
    {
        var now = _clock.UtcNow;
        var expired = await _assignments.GetExpiredPendingAsync(now, ExpirationBatchSize, ct);
        var processed = 0;

        foreach (var candidate in expired)
        {
            var outcome = await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
            {
                var assignment = await _assignments.GetByIdForExecutorAsync(
                    candidate.ExecutorAssignmentId, candidate.ExecutorId, token);

                if (assignment is null
                    || assignment.Status != ExecutorAssignmentStatus.Pending
                    || assignment.AcceptDeadline is null
                    || assignment.AcceptDeadline > now)
                {
                    return (Processed: false, Emails: new List<EmailMessage>());
                }

                assignment.Status = ExecutorAssignmentStatus.Declined;
                assignment.EndedAt = now;
                assignment.EndReason = "Accept SLA expired";
                await _tx.SaveChangesAsync(token);

                _audit.Record(
                    AuditActions.ExecutorTimedOut,
                    null,
                    AuditResults.Success,
                    "ExecutorAssignment",
                    assignment.ExecutorAssignmentId);

                var emails = new List<EmailMessage>();
                AddNoExecutorNotice(
                    assignment.Vault,
                    $"The pending executor assignment for vault '{assignment.Vault.VaultName}' expired without a response.",
                    emails,
                    await OwnerCanChooseAsync(assignment.Vault, token),
                    "ExecutorAcceptExpired",
                    "Executor assignment expired");

                return (Processed: true, Emails: emails);
            }, IsolationLevel.Serializable, ct));

            if (outcome.Processed)
            {
                processed++;
                EnqueueEmails(outcome.Emails);
            }
        }

        return processed;
    }

    /// <summary>True when the owner can still invite or choose an executor: the vault is Active and has no open handover case.</summary>
    private async Task<bool> OwnerCanChooseAsync(Vault vault, CancellationToken ct)
        => vault.Status == VaultStatus.Active && !await _handoverRequests.HasOpenForVaultAsync(vault.VaultId, ct);

    /// <summary>Tells the owner (in-app + email) that the vault has no executor.</summary>
    private void AddNoExecutorNotice(
        Vault vault, string what, List<EmailMessage> emails, bool ownerCanChoose,
        string type = "VaultHasNoExecutor", string title = "Vault has no executor")
    {
        var message = ownerCanChoose
            ? $"{what} The vault has no executor now: invite a person by email or choose another executor. " +
              "If you do nothing, an executor is only picked automatically once a handover case is opened."
            : $"{what} The system will assign a replacement executor for this vault.";
        _notifications.AddInApp(vault.OwnerId, type, title, message, "Vault", vault.VaultId);
        if (!string.IsNullOrWhiteSpace(vault.Owner?.Email))
        {
            emails.Add(_notifications.CreateEmail(vault.Owner.Email, "Your vault has no executor", message));
        }
    }

    private Task<EffectiveHandoverPolicy> GetPolicyAsync(CancellationToken ct)
        => _policies is not null
            ? _policies.GetHandoverPolicyAsync(ct)
            : Task.FromResult(new EffectiveHandoverPolicy(
                _options.ExecutorAcceptSlaDays,
                _options.ExecutorMaxActiveCases,
                _options.LegalMaxActiveCases,
                _options.CoolingOffHours));

    private int RequireUserId()
        => _currentUser.UserId ?? throw new ForbiddenException("Authenticated user context is missing.");

    internal static void EnsureVaultEditableForExecutorChange(VaultStatus status)
    {
        if (status == VaultStatus.Closed)
        {
            throw new ConflictException(
                "Executor cannot be modified because this vault is closed.",
                "VAULT_CLOSED");
        }

        if (status is not (VaultStatus.Draft or VaultStatus.Active))
        {
            throw new ConflictException(
                $"Executor cannot be modified when the vault is in status '{status}'.",
                "VAULT_INVALID_STATE");
        }
    }

    private async Task<(ExecutorInvitationDto? Pending, ExecutorInvitationDto? Latest)> LoadInvitationsAsync(
        int vaultId, CancellationToken ct)
    {
        var latest = await _invitations.GetLatestForVaultAsync(vaultId, InvitationType.Executor, ct);
        if (latest is null)
        {
            return (null, null);
        }

        var dto = latest.ToDto(_clock.UtcNow);
        return (dto.Status == nameof(InvitationStatus.Pending) ? dto : null, dto);
    }

    private static VaultExecutorDto BuildVaultExecutorDto(
        Vault vault, IReadOnlyList<ExecutorAssignment> history,
        (ExecutorInvitationDto? Pending, ExecutorInvitationDto? Latest) invitations)
    {
        var mapped = history
            .Select(a => a.ToDto(vault.VaultName, vault.OwnerId, vault.Owner?.FullName))
            .ToList();

        var current = mapped.FirstOrDefault(a =>
            a.Status == nameof(ExecutorAssignmentStatus.Pending) ||
            a.Status == nameof(ExecutorAssignmentStatus.Active));

        var pastHistory = mapped
            .Where(a => current is null || a.AssignmentId != current.AssignmentId)
            .ToList();

        return new VaultExecutorDto(vault.VaultId, vault.VaultName, current, pastHistory, invitations.Pending, invitations.Latest);
    }

    private void EnqueueEmails(IReadOnlyList<EmailMessage> emails)
    {
        foreach (var email in emails)
        {
            _emailDispatcher.Enqueue(email);
        }
    }
}
