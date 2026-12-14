using System.Data;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.DTOs.Owner;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.BLL.Workflow;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.Extensions.Options;

namespace DigitalVault.BLL.Services.Handover;

public sealed class OwnerHaltService : IOwnerHaltService
{
    private readonly IHandoverRequestRepository _handoverRequests;
    private readonly ILegalVerificationRepository _legalVerifications;
    private readonly IProofOfLifeRepository _proofOfLife;
    private readonly IUserRepository _users;
    private readonly IOtpChallengeRepository _otpChallenges;
    private readonly IOtpService _otp;
    private readonly INotificationService _notifications;
    private readonly IAuditService _audit;
    private readonly ITransactionManager _tx;
    private readonly IEmailDispatcher _emailDispatcher;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;
    private readonly OtpOptions _otpOptions;
    private readonly IHandoverRealtimeNotifier _realtime;

    public OwnerHaltService(
        IHandoverRequestRepository handoverRequests,
        ILegalVerificationRepository legalVerifications,
        IProofOfLifeRepository proofOfLife,
        IUserRepository users,
        IOtpChallengeRepository otpChallenges,
        IOtpService otp,
        INotificationService notifications,
        IAuditService audit,
        ITransactionManager tx,
        IEmailDispatcher emailDispatcher,
        ICurrentUser currentUser,
        IClock clock,
        IOptions<OtpOptions> otpOptions,
        IHandoverRealtimeNotifier? realtime = null)
    {
        _handoverRequests = handoverRequests;
        _legalVerifications = legalVerifications;
        _proofOfLife = proofOfLife;
        _users = users;
        _otpChallenges = otpChallenges;
        _otp = otp;
        _notifications = notifications;
        _audit = audit;
        _tx = tx;
        _emailDispatcher = emailDispatcher;
        _currentUser = currentUser;
        _clock = clock;
        _otpOptions = otpOptions.Value;
        _realtime = realtime ?? NullHandoverRealtimeNotifier.Instance;
    }

    public async Task<RequestStepUpResponse> RequestHaltStepUpAsync(CancellationToken ct = default)
    {
        var actorId = RequireUserId();

        var outcome = await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
        {
            var user = await _users.GetByIdWithRolesAsync(actorId, token)
                ?? throw new NotFoundException("User account not found.");

            var now = _clock.UtcNow;
            if (await _otp.IsInCooldownAsync(actorId, OtpPurpose.OwnerHaltStepUp, now, token))
            {
                var latest = await _otpChallenges.GetLatestAsync(actorId, OtpPurpose.OwnerHaltStepUp, token);
                var existingExpiry = latest is not null && latest.ExpiresAt > now
                    ? latest.ExpiresAt
                    : now.AddMinutes(_otpOptions.ExpiryMinutes);
                return (ExpiresAt: existingExpiry, Email: (EmailMessage?)null);
            }

            var code = await _otp.IssueAsync(actorId, OtpPurpose.OwnerHaltStepUp, now, token);
            var expiresAt = now.AddMinutes(_otpOptions.ExpiryMinutes);
            var email = _notifications.CreateEmail(
                user.Email,
                "Your DigitalVault handover halt verification code",
                $"Your step-up verification code to halt a handover case is {code}. It expires in {_otpOptions.ExpiryMinutes} minute(s). " +
                "If you did not request this, secure your account immediately.");

            return (ExpiresAt: expiresAt, Email: (EmailMessage?)email);
        }, IsolationLevel.ReadCommitted, ct));

        if (outcome.Email is not null)
        {
            _emailDispatcher.Enqueue(outcome.Email);
        }

        return new RequestStepUpResponse(outcome.ExpiresAt);
    }

    public async Task<HaltCaseResultDto> HaltCaseAsync(
        int caseId, HaltCaseRequest request, CancellationToken ct = default)
    {
        var actorId = RequireUserId();

        var outcome = await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
        {
            var now = _clock.UtcNow;
            var handover = await _handoverRequests.GetByIdForOwnerAsync(caseId, actorId, token)
                ?? throw new NotFoundException("The requested handover case was not found.");

            var nextStatus = HandoverStateMachine.EnsureCanTransition(handover.Status, HandoverAction.OwnerHalt);

            if (!await _otp.VerifyAsync(actorId, OtpPurpose.OwnerHaltStepUp, request.OtpCode.Trim(), now, token))
            {
                return (OtpOk: false, Result: (HaltCaseResultDto?)null, Version: Guid.Empty, Emails: new List<EmailMessage>());
            }

            var fromStatus = handover.Status;
            var reason = TextUtil.TruncateOrNull(request.Reason.Trim(), 1000);

            handover.Status = nextStatus;
            handover.CancelReason = reason;
            handover.CancelledAt = now;
            handover.CancelledByUserId = actorId;
            handover.Vault.Status = VaultStatus.Active;

            var pol = await _proofOfLife.GetByUserIdAsync(actorId, token);
            if (pol is not null)
            {
                pol.Status = ProofOfLifeStatus.Active;
                pol.LastPingAt = now;
                pol.NextPingDue = now.AddDays(pol.FrequencyDays);
                pol.MissedCount = 0;
                pol.LastReminderSentAt = null;
            }

            _handoverRequests.AddStatusHistory(new HandoverStatusHistory
            {
                RequestId = handover.RequestId,
                FromStatus = fromStatus,
                ToStatus = nextStatus,
                Action = nameof(HandoverAction.OwnerHalt),
                ActorUserId = actorId,
                ActorRole = RoleNames.Owner,
                Reason = reason,
                OccurredAt = now,
            });

            _audit.Record(AuditActions.HandoverHalted, actorId, AuditResults.Success, "HandoverRequest", handover.RequestId);

            var emails = new List<EmailMessage>();
            if (handover.ExecutorId.HasValue)
            {
                var msg = $"Handover case {handover.CaseNumber} for vault '{handover.Vault.VaultName}' was halted by the vault owner.";
                _notifications.AddInApp(
                    handover.ExecutorId.Value,
                    "HandoverHalted",
                    "Handover case halted by owner",
                    msg,
                    "HandoverRequest",
                    handover.RequestId);

                if (!string.IsNullOrWhiteSpace(handover.Executor?.Email))
                {
                    emails.Add(_notifications.CreateEmail(
                        handover.Executor.Email,
                        $"Handover case {handover.CaseNumber} halted",
                        msg));
                }
            }

            // Pending_Legal: the verifier with the open review. Approved: the verifier of the latest round who approved it.
            var pendingVerification = await _legalVerifications.GetPendingByRequestAsync(handover.RequestId, token)
                ?? (fromStatus == HandoverRequestStatus.Approved
                    ? await _legalVerifications.GetLatestByRequestAsync(handover.RequestId, token)
                    : null);
            if (pendingVerification is not null)
            {
                var verifierMsg = $"Handover case {handover.CaseNumber} for vault '{handover.Vault.VaultName}' was halted by the vault owner and no longer requires legal review.";
                _notifications.AddInApp(
                    pendingVerification.VerifierId,
                    "HandoverHalted",
                    "Handover case halted by owner",
                    verifierMsg,
                    "HandoverRequest",
                    handover.RequestId);

                if (!string.IsNullOrWhiteSpace(pendingVerification.Verifier?.Email))
                {
                    emails.Add(_notifications.CreateEmail(
                        pendingVerification.Verifier.Email,
                        $"Handover case {handover.CaseNumber} halted",
                        verifierMsg));
                }
            }

            var dto = new HaltCaseResultDto(
                handover.RequestId,
                handover.CaseNumber,
                handover.Status.ToString(),
                handover.VaultId,
                handover.Vault.Status.ToString(),
                now,
                reason ?? string.Empty);

            return (OtpOk: true, Result: (HaltCaseResultDto?)dto, Version: handover.ConcurrencyStamp, Emails: emails);
        }, IsolationLevel.Serializable, ct));

        if (!outcome.OtpOk)
        {
            throw new ValidationException("The step-up OTP code is invalid or has expired.", code: "INVALID_OTP");
        }

        foreach (var email in outcome.Emails)
        {
            _emailDispatcher.Enqueue(email);
        }

        await _realtime.NotifyCaseStatusChangedAsync(
            outcome.Result!.CaseId,
            outcome.Result.Status,
            outcome.Version,
            ct);

        return outcome.Result;
    }

    private int RequireUserId()
        => _currentUser.UserId ?? throw new ForbiddenException("Authenticated user context is missing.");
}
