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

            // The vault is NOT closed automatically: the assigned Executor completes the handover manually.
            // When the last known grant is confirmed, only tell the Executor that they may complete it.
            var emails = new List<EmailMessage>();
            var hasUnreceived = await _handoverRequests.HasUnreceivedCasesAsync(
                handoverCase.RequestId, handoverCase.HandoverId, token);

            if (!hasUnreceived
                && handoverCase.Request.Status == HandoverRequestStatus.In_Progress
                && handoverCase.Request.ExecutorId.HasValue)
            {
                var message = $"All beneficiaries have confirmed receipt for handover case {handoverCase.Request.CaseNumber}. You can complete the handover when you consider it done.";
                _notifications.AddInApp(
                    handoverCase.Request.ExecutorId.Value,
                    "AllReceiptsConfirmed",
                    "All beneficiaries confirmed receipt",
                    message,
                    "HandoverRequest",
                    handoverCase.RequestId);

                if (!string.IsNullOrWhiteSpace(handoverCase.Request.Executor?.Email))
                {
                    emails.Add(_notifications.CreateEmail(
                        handoverCase.Request.Executor.Email,
                        $"Handover case {handoverCase.Request.CaseNumber}: all receipts confirmed",
                        message));
                }
            }

            var dto = new BeneficiaryReceiptDto(
                receipt.ReceiptId,
                handoverCase.HandoverId,
                handoverCase.RequestId,
                handoverCase.Assignment.AssetId,
                handoverCase.Assignment.Asset.AssetName,
                handoverCase.Status.ToString(),
                handoverCase.Request.Status.ToString(),
                false,
                receipt.ConfirmationNote,
                receipt.ConfirmedAt);

            return (Dto: dto, Emails: emails);
        }, IsolationLevel.Serializable, ct));

        foreach (var email in outcome.Emails)
        {
            _emailDispatcher.Enqueue(email);
        }

        return outcome.Dto;
    }
}
