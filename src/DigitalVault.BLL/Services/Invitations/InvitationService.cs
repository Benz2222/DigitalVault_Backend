using System.Data;
using System.Security.Cryptography;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.DTOs.Invitations;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Mapping;
using DigitalVault.BLL.Security;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.BLL.Services.Executor;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace DigitalVault.BLL.Services.Invitations;

/// <summary>
/// Executor invitations by email. The token only exists in the email link (only its SHA-256 is stored) and is never
/// logged, audited or returned by an API. The signed-in user's verified email is the proof when answering.
/// </summary>
public sealed class InvitationService : IInvitationService
{
    public const int ExpiryDays = 7;
    private const int ExpireBatchSize = 50;

    /// <summary>Same owner + same email: minimum gap between two invitations (any vault, any status).</summary>
    public const int CooldownSeconds = 60;

    /// <summary>Maximum invitations one owner can create in a rolling 24 hours.</summary>
    public const int DailyLimit = 20;

    private readonly IInvitationRepository _invitations;
    private readonly IVaultRepository _vaults;
    private readonly IHandoverRequestRepository _handoverRequests;
    private readonly IExecutorAssignmentRepository _assignments;
    private readonly IUserRepository _users;
    private readonly INotificationService _notifications;
    private readonly IAuditService _audit;
    private readonly ITransactionManager _tx;
    private readonly IEmailDispatcher _emailDispatcher;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;
    private readonly FrontendOptions _frontend;

    public InvitationService(
        IInvitationRepository invitations,
        IVaultRepository vaults,
        IHandoverRequestRepository handoverRequests,
        IExecutorAssignmentRepository assignments,
        IUserRepository users,
        INotificationService notifications,
        IAuditService audit,
        ITransactionManager tx,
        IEmailDispatcher emailDispatcher,
        ICurrentUser currentUser,
        IClock clock,
        IOptions<FrontendOptions> frontend)
    {
        _invitations = invitations;
        _vaults = vaults;
        _handoverRequests = handoverRequests;
        _assignments = assignments;
        _users = users;
        _notifications = notifications;
        _audit = audit;
        _tx = tx;
        _emailDispatcher = emailDispatcher;
        _currentUser = currentUser;
        _clock = clock;
        _frontend = frontend.Value;
    }

    public async Task<ExecutorInvitationDto> InviteExecutorAsync(
        int vaultId, InviteExecutorRequest request, CancellationToken ct = default)
    {
        var ownerId = _currentUser.RequireUserId();
        var email = EmailNormalizer.Normalize(request.Email);
        if (!EmailNormalizer.IsPlausible(email))
        {
            throw new ValidationException(
                "One or more validation errors occurred.",
                new Dictionary<string, string[]> { ["email"] = ["A valid email address is required."] });
        }

        var outcome = await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
        {
            var now = _clock.UtcNow;
            var vault = await _vaults.GetOwnedWithOwnerAsync(vaultId, ownerId, token)
                ?? throw new NotFoundException("The requested vault was not found.");

            ExecutorAssignmentService.EnsureVaultEditableForExecutorChange(vault.Status);
            if (await _handoverRequests.HasOpenForVaultAsync(vaultId, token))
            {
                throw new ConflictException(
                    "Executor cannot be changed while a handover request is open for this vault.",
                    "VAULT_INVALID_STATE");
            }

            if (EmailNormalizer.Normalize(vault.Owner?.Email) == email)
            {
                throw new BusinessRuleException("You cannot invite yourself as the executor of your own vault.", "CANNOT_INVITE_SELF");
            }

            if (await _assignments.GetOpenByVaultAsync(vaultId, token) is not null)
            {
                throw new ConflictException(
                    "The vault already has an executor. Revoke the current executor first.",
                    "EXECUTOR_ALREADY_ASSIGNED");
            }

            // Anti-spam, from the invitations table itself (so it also holds across vaults and across app instances).
            var lastToSameEmail = await _invitations.GetLatestCreatedAtForOwnerAndEmailAsync(ownerId, email, token);
            if (lastToSameEmail is not null && now - lastToSameEmail.Value < TimeSpan.FromSeconds(CooldownSeconds))
            {
                throw new ConflictException(
                    $"This address was invited a moment ago. Please wait {CooldownSeconds} seconds before inviting it again.",
                    "INVITATION_COOLDOWN");
            }

            if (await _invitations.CountCreatedByOwnerSinceAsync(ownerId, now.AddHours(-24), token) >= DailyLimit)
            {
                throw new BusinessRuleException(
                    $"You can send at most {DailyLimit} invitations per 24 hours.",
                    "INVITATION_DAILY_LIMIT");
            }

            var pending = await _invitations.GetPendingForUpdateAsync(vaultId, InvitationType.Executor, token);
            if (pending is not null)
            {
                // A new invitation replaces the old one (this is also "resend" / "change email").
                pending.Status = InvitationStatus.Revoked;
                pending.RespondedAt = now;
                _audit.Record(AuditActions.InvitationRevoked, ownerId, AuditResults.Success, "Invitation", pending.InvitationId);
                await _tx.SaveChangesAsync(token); // free the one-Pending-per-vault unique index before the insert
            }

            var rawToken = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
            var invitation = new Invitation
            {
                VaultId = vaultId,
                Email = email,
                InvitationType = InvitationType.Executor,
                TokenHash = SecretHasher.Sha256Hex(rawToken),
                Status = InvitationStatus.Pending,
                InvitedByUserId = ownerId,
                CreatedAt = now,
                ExpiresAt = now.AddDays(ExpiryDays),
            };
            _invitations.Add(invitation);
            await _tx.SaveChangesAsync(token);

            _audit.Record(AuditActions.InvitationCreated, ownerId, AuditResults.Success, "Invitation", invitation.InvitationId);

            // Same outcome whether or not the address has an account: only an Active account also gets an in-app notice (no token).
            var invitee = await _users.GetByEmailAsync(email, token);
            if (invitee is not null && invitee.Status == UserStatus.Active)
            {
                _notifications.AddInApp(
                    invitee.UserId,
                    "ExecutorInvitation",
                    "You were invited as an executor",
                    $"{vault.Owner?.FullName} invited you to be the executor of the vault '{vault.VaultName}'. Open Invitations to answer before {invitation.ExpiresAt:yyyy-MM-dd}.",
                    "Invitation",
                    invitation.InvitationId);
            }

            var body = $"{vault.Owner?.FullName} invited you to be the executor of the vault '{vault.VaultName}' on DigitalVault. " +
                       $"Open this link to answer the invitation (it expires on {invitation.ExpiresAt:yyyy-MM-dd}): {BuildLink(rawToken)}\n" +
                       "Sign in, or register first, with this email address. If you do not know the sender, ignore this message.";
            var mail = _notifications.CreateEmail(email, "You were invited as a DigitalVault executor", body);
            return (Dto: invitation.ToDto(now), Email: mail);
        }, IsolationLevel.Serializable, ct));

        _emailDispatcher.Enqueue(outcome.Email);
        return outcome.Dto;
    }

    public async Task RevokeExecutorInvitationAsync(int vaultId, int invitationId, CancellationToken ct = default)
    {
        var ownerId = _currentUser.RequireUserId();
        await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
        {
            var now = _clock.UtcNow;
            var invitation = await _invitations.GetForOwnerAsync(invitationId, vaultId, ownerId, token)
                ?? throw new NotFoundException("The requested invitation was not found.");

            if (invitation.EffectiveStatus(now) != nameof(InvitationStatus.Pending))
            {
                throw new ConflictException("Only a pending invitation can be revoked.", "INVITATION_INVALID_STATE");
            }

            invitation.Status = InvitationStatus.Revoked;
            invitation.RespondedAt = now;
            _audit.Record(AuditActions.InvitationRevoked, ownerId, AuditResults.Success, "Invitation", invitation.InvitationId);
            return true;
        }, IsolationLevel.ReadCommitted, ct));
    }

    public async Task<InvitationLookupDto> LookupAsync(LookupInvitationRequest request, CancellationToken ct = default)
    {
        var token = request.Token?.Trim();
        if (string.IsNullOrEmpty(token))
        {
            throw new NotFoundException("The invitation was not found.");
        }

        var invitation = await _invitations.GetByTokenHashAsync(SecretHasher.Sha256Hex(token), ct)
            ?? throw new NotFoundException("The invitation was not found.");

        return new InvitationLookupDto(
            invitation.InvitationId,
            invitation.InvitationType.ToString(),
            invitation.Vault.Owner.FullName,
            invitation.Vault.VaultName,
            InvitationMapping.MaskEmail(invitation.Email),
            invitation.EffectiveStatus(_clock.UtcNow),
            invitation.ExpiresAt);
    }

    public async Task<IReadOnlyList<MyInvitationDto>> ListMineAsync(CancellationToken ct = default)
    {
        var userId = _currentUser.RequireUserId();
        var user = await _users.GetByIdWithRolesAsync(userId, ct) ?? throw new NotFoundException("User account not found.");
        var rows = await _invitations.ListPendingForEmailAsync(EmailNormalizer.Normalize(user.Email), _clock.UtcNow, ct);
        return rows.Select(i => new MyInvitationDto(
            i.InvitationId, i.InvitationType.ToString(), i.Vault.Owner.FullName, i.Vault.VaultName,
            nameof(InvitationStatus.Pending), i.CreatedAt, i.ExpiresAt)).ToList();
    }

    public async Task<AcceptInvitationResultDto> AcceptAsync(int invitationId, CancellationToken ct = default)
    {
        var userId = _currentUser.RequireUserId();

        var outcome = await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
        {
            var now = _clock.UtcNow;
            var user = await _users.GetByIdForUpdateAsync(userId, token)
                ?? throw new NotFoundException("User account not found.");
            var invitation = await LoadPendingForUserAsync(invitationId, user, now, token);
            var vault = invitation.Vault;

            if (vault.Status is not (VaultStatus.Active or VaultStatus.Draft)
                || await _handoverRequests.HasOpenForVaultAsync(vault.VaultId, token))
            {
                throw new ConflictException("The vault can not get an executor right now.", "VAULT_INVALID_STATE");
            }

            if (await _assignments.GetOpenByVaultAsync(vault.VaultId, token) is not null)
            {
                throw new ConflictException("The vault already has an executor.", "EXECUTOR_ALREADY_ASSIGNED");
            }

            // Capacity and "accepting cases" do not apply: this is a person the owner chose, not a professional.
            var snapshot = await _assignments.GetCandidateSnapshotAsync(userId, vault.VaultId, now, token);
            var reason = user.Status != UserStatus.Active ? "Your account is not active."
                : snapshot is null || snapshot.IsVaultOwner ? "The owner cannot be the executor of their own vault."
                : snapshot.IsVaultBeneficiary ? "A beneficiary of the vault cannot be its executor."
                : user.Roles.Any(r => r.RoleName is RoleNames.Admin or RoleNames.LegalVerifier)
                    ? "An Admin or LegalVerifier account cannot be an executor."
                : null;
            if (reason is not null)
            {
                throw new BusinessRuleException(reason, "EXECUTOR_NOT_ELIGIBLE");
            }

            if (!user.Roles.Any(r => r.RoleName == RoleNames.Executor))
            {
                var role = await _users.GetRoleByNameAsync(RoleNames.Executor, token)
                    ?? throw new InvalidOperationException("Role 'Executor' is not seeded.");
                user.Roles.Add(role); // roles are re-read from the DB on every request, so the same access token keeps working
            }

            var assignment = new ExecutorAssignment
            {
                VaultId = vault.VaultId,
                ExecutorId = userId,
                Status = ExecutorAssignmentStatus.Active,
                AssignmentMethod = ExecutorAssignmentMethod.OwnerNominated,
                AssignedByUserId = invitation.InvitedByUserId,
                AssignedAt = now,
                RespondedAt = now,
            };
            _assignments.Add(assignment);

            invitation.Status = InvitationStatus.Accepted;
            invitation.RespondedByUserId = userId;
            invitation.RespondedAt = now;
            await _tx.SaveChangesAsync(token);

            _audit.Record(AuditActions.InvitationAccepted, userId, AuditResults.Success, "Invitation", invitation.InvitationId);
            _audit.Record(AuditActions.ExecutorAccepted, userId, AuditResults.Success, "ExecutorAssignment", assignment.ExecutorAssignmentId);

            var message = $"{user.FullName} accepted your invitation and is now the executor of the vault '{vault.VaultName}'.";
            _notifications.AddInApp(vault.OwnerId, "ExecutorInvitationAccepted", "Executor invitation accepted", message, "Vault", vault.VaultId);
            var emails = OwnerEmail(vault, "Your executor invitation was accepted", message);

            var dto = new AcceptInvitationResultDto(
                invitation.InvitationId, invitation.Status.ToString(), vault.VaultId, vault.VaultName, assignment.ExecutorAssignmentId);
            return (Dto: dto, Emails: emails);
        }, IsolationLevel.Serializable, ct));

        EnqueueEmails(outcome.Emails);
        return outcome.Dto;
    }

    public async Task<DeclineInvitationResultDto> DeclineAsync(int invitationId, CancellationToken ct = default)
    {
        var userId = _currentUser.RequireUserId();

        var outcome = await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
        {
            var now = _clock.UtcNow;
            var user = await _users.GetByIdWithRolesAsync(userId, token)
                ?? throw new NotFoundException("User account not found.");
            var invitation = await LoadPendingForUserAsync(invitationId, user, now, token);
            var vault = invitation.Vault;

            invitation.Status = InvitationStatus.Declined;
            invitation.RespondedByUserId = userId;
            invitation.RespondedAt = now;
            _audit.Record(AuditActions.InvitationDeclined, userId, AuditResults.Success, "Invitation", invitation.InvitationId);

            var message = $"{user.FullName} declined your invitation to be the executor of the vault '{vault.VaultName}'. You can invite or choose another executor.";
            _notifications.AddInApp(vault.OwnerId, "ExecutorInvitationDeclined", "Executor invitation declined", message, "Vault", vault.VaultId);
            var emails = OwnerEmail(vault, "Your executor invitation was declined", message);

            return (Dto: new DeclineInvitationResultDto(invitation.InvitationId, invitation.Status.ToString(), vault.VaultId, vault.VaultName),
                Emails: emails);
        }, IsolationLevel.Serializable, ct));

        EnqueueEmails(outcome.Emails);
        return outcome.Dto;
    }

    public async Task<int> ProcessExpiredAsync(CancellationToken ct = default)
    {
        var outcome = await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
        {
            var now = _clock.UtcNow;
            var expired = await _invitations.GetExpiredPendingAsync(now, ExpireBatchSize, token);
            var emails = new List<EmailMessage>();
            foreach (var invitation in expired)
            {
                invitation.Status = InvitationStatus.Expired;
                _audit.Record(AuditActions.InvitationExpired, null, AuditResults.Success, "Invitation", invitation.InvitationId);

                var vault = invitation.Vault;
                var message = $"Your invitation to {invitation.Email} to be the executor of the vault '{vault.VaultName}' expired without an answer. You can invite someone again.";
                _notifications.AddInApp(vault.OwnerId, "ExecutorInvitationExpired", "Executor invitation expired", message, "Vault", vault.VaultId);
                emails.AddRange(OwnerEmail(vault, "Your executor invitation expired", message));
            }

            return (Count: expired.Count, Emails: emails);
        }, IsolationLevel.Serializable, ct));

        EnqueueEmails(outcome.Emails);
        return outcome.Count;
    }

    /// <summary>The invitation addressed to the user's email (anything else is a 404), still answerable.</summary>
    private async Task<Invitation> LoadPendingForUserAsync(int invitationId, User user, DateTime now, CancellationToken ct)
    {
        var invitation = await _invitations.GetForEmailAsync(invitationId, EmailNormalizer.Normalize(user.Email), ct)
            ?? throw new NotFoundException("The requested invitation was not found.");

        if (invitation.Status == InvitationStatus.Expired
            || (invitation.Status == InvitationStatus.Pending && invitation.ExpiresAt <= now))
        {
            throw new ConflictException("This invitation has expired.", "INVITATION_EXPIRED");
        }

        if (invitation.Status != InvitationStatus.Pending)
        {
            throw new ConflictException("This invitation can no longer be answered.", "INVITATION_INVALID_STATE");
        }

        return invitation;
    }

    private List<EmailMessage> OwnerEmail(Vault vault, string subject, string message)
        => string.IsNullOrWhiteSpace(vault.Owner?.Email)
            ? []
            : [_notifications.CreateEmail(vault.Owner.Email, subject, message)];

    private string BuildLink(string rawToken)
    {
        var url = string.IsNullOrWhiteSpace(_frontend.InvitationUrl)
            ? new FrontendOptions().InvitationUrl
            : _frontend.InvitationUrl.Trim();
        return $"{url}?token={rawToken}";
    }

    private void EnqueueEmails(IEnumerable<EmailMessage> emails)
    {
        foreach (var email in emails)
        {
            _emailDispatcher.Enqueue(email);
        }
    }
}
