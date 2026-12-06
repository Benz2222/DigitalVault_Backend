using System.Data;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.DTOs.Beneficiary;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.BLL.Workflow;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;

namespace DigitalVault.BLL.Services.Handover;

public sealed class BeneficiaryReceiptService : IBeneficiaryReceiptService
{
    private readonly IHandoverRequestRepository _handoverRequests;
    private readonly IExecutorAssignmentRepository _assignments;
    private readonly INotificationService _notifications;
    private readonly IAuditService _audit;
    private readonly ITransactionManager _tx;
    private readonly IEmailDispatcher _emailDispatcher;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;
    private readonly IHandoverRealtimeNotifier _realtime;

    public BeneficiaryReceiptService(
        IHandoverRequestRepository handoverRequests,
        IExecutorAssignmentRepository assignments,
        INotificationService notifications,
        IAuditService audit,
        ITransactionManager tx,
        IEmailDispatcher emailDispatcher,
        ICurrentUser currentUser,
        IClock clock,
        IHandoverRealtimeNotifier? realtime = null)
    {
        _handoverRequests = handoverRequests;
        _assignments = assignments;
        _notifications = notifications;
        _audit = audit;
        _tx = tx;
        _emailDispatcher = emailDispatcher;
        _currentUser = currentUser;
        _clock = clock;
        _realtime = realtime ?? NullHandoverRealtimeNotifier.Instance;
    }

    public async Task<BeneficiaryReceiptDto> ConfirmReceiptAsync(
        int grantId, ConfirmReceiptRequest request, CancellationToken ct = default)
    {
        var actorId = _currentUser.UserId
            ?? throw new ForbiddenException("Authenticated user context is missing.");

        var outcome = await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
        {
            var now = _clock.UtcNow;
            var handoverCase = await _handoverRequests.GetCaseForBeneficiaryAsync(grantId, actorId, token)
                ?? throw new NotFoundException("The requested inheritance grant was not found.");

            if (handoverCase.Status is HandoverCaseStatus.Pending or HandoverCaseStatus.Cancelled)
            {
                throw new NotFoundException("The requested inheritance grant was not found.");
            }

            if (handoverCase.Status != HandoverCaseStatus.In_Progress)
            {
                throw new ConflictException(
                    "Receipt has already been confirmed for this inheritance grant.",
                    "HANDOVER_INVALID_STATE");
            }

            var note = string.IsNullOrWhiteSpace(request.Note)
                ? null
                : TextUtil.TruncateOrNull(request.Note.Trim(), 1000);

            var receipt = new BeneficiaryReceipt
            {
                HandoverId = handoverCase.HandoverId,
                BeneficiaryId = actorId,
                Status = BeneficiaryReceiptStatus.Confirmed,
                ConfirmationNote = note,
                ConfirmedAt = now,
            };

            _handoverRequests.AddReceipt(receipt);
            handoverCase.Status = HandoverCaseStatus.Received;
            handoverCase.ReceivedAt = now;
            await _tx.SaveChangesAsync(token);

            _audit.Record(
                AuditActions.BeneficiaryReceiptConfirmed,
                actorId,
                AuditResults.Success,
                "HandoverCase",
                handoverCase.HandoverId);

            var emails = new List<EmailMessage>();
            var autoCompleted = false;

            var hasUnreceived = await _handoverRequests.HasUnreceivedCasesAsync(
                handoverCase.RequestId, handoverCase.HandoverId, token);

            if (!hasUnreceived && handoverCase.Request.Status == HandoverRequestStatus.In_Progress)
            {
                var nextRequestStatus = HandoverStateMachine.EnsureCanTransition(
                    handoverCase.Request.Status, HandoverAction.CompleteHandover);

                handoverCase.Request.Status = nextRequestStatus;
                handoverCase.Request.CompletedAt = now;
                handoverCase.Request.Vault.Status = VaultStatus.Closed;

                var openAssignment = await _assignments.GetOpenByVaultAsync(handoverCase.Request.VaultId, token);
                if (openAssignment is not null)
                {
                    openAssignment.Status = ExecutorAssignmentStatus.Completed;
                    openAssignment.EndedAt = now;
                    openAssignment.EndReason = "Handover completed.";
                }

                _handoverRequests.AddStatusHistory(new HandoverStatusHistory
                {
                    RequestId = handoverCase.RequestId,
                    FromStatus = HandoverRequestStatus.In_Progress,
                    ToStatus = nextRequestStatus,
                    Action = nameof(HandoverAction.CompleteHandover),
                    ActorUserId = actorId,
                    ActorRole = RoleNames.Beneficiary,
                    Reason = "All beneficiaries confirmed receipt.",
                    OccurredAt = now,
                });

                _audit.Record(
                    AuditActions.HandoverCompleted,
                    actorId,
                    AuditResults.Success,
                    "HandoverRequest",
                    handoverCase.RequestId);

                _audit.Record(
                    AuditActions.VaultClosed,
                    actorId,
                    AuditResults.Success,
                    "Vault",
                    handoverCase.Request.VaultId);

                if (handoverCase.Request.ExecutorId.HasValue)
                {
                    var message = $"All beneficiaries have confirmed receipt for handover case {handoverCase.Request.CaseNumber}. The vault is now closed.";
                    _notifications.AddInApp(
                        handoverCase.Request.ExecutorId.Value,
                        "HandoverCompleted",
                        "Handover completed",
                        message,
                        "HandoverRequest",
                        handoverCase.RequestId);

                    if (!string.IsNullOrWhiteSpace(handoverCase.Request.Executor?.Email))
                    {
                        emails.Add(_notifications.CreateEmail(
                            handoverCase.Request.Executor.Email,
                            $"Handover case {handoverCase.Request.CaseNumber} completed",
                            message));
                    }
                }

                autoCompleted = true;
            }

            var dto = new BeneficiaryReceiptDto(
                receipt.ReceiptId,
                handoverCase.HandoverId,
                handoverCase.RequestId,
                handoverCase.Assignment.AssetId,
                handoverCase.Assignment.Asset.AssetName,
                handoverCase.Status.ToString(),
                handoverCase.Request.Status.ToString(),
                autoCompleted,
                receipt.ConfirmationNote,
                receipt.ConfirmedAt);

            return (
                Dto: dto,
                AutoCompleted: autoCompleted,
                RequestId: handoverCase.RequestId,
                RequestStatus: handoverCase.Request.Status.ToString(),
                RequestVersion: handoverCase.Request.ConcurrencyStamp,
                Emails: emails);
        }, IsolationLevel.Serializable, ct));

        foreach (var email in outcome.Emails)
        {
            _emailDispatcher.Enqueue(email);
        }

        if (outcome.AutoCompleted)
        {
            await _realtime.NotifyCaseStatusChangedAsync(
                outcome.RequestId,
                outcome.RequestStatus,
                outcome.RequestVersion,
                ct);
        }

        return outcome.Dto;
    }
}
