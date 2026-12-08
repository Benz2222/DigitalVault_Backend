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

namespace DigitalVault.BLL.Services.Legal;

public sealed class LegalVerifierAssignmentService : ILegalVerifierAssignmentService
{
    public const string NoEligibleLegalVerifierCode = "NO_ELIGIBLE_LEGAL_VERIFIER";

    private readonly ILegalVerificationRepository _legalVerifications;
    private readonly INotificationRepository _notificationRepo;
    private readonly INotificationService _notifications;
    private readonly IAuditService _audit;
    private readonly IRandomProvider _random;
    private readonly ITransactionManager _tx;
    private readonly IClock _clock;
    private readonly HandoverOptions _options;
    private readonly IRuntimePolicyProvider? _policies;

    public LegalVerifierAssignmentService(
        ILegalVerificationRepository legalVerifications,
        INotificationRepository notificationRepo,
        INotificationService notifications,
        IAuditService audit,
        IRandomProvider random,
        ITransactionManager tx,
        IClock clock,
        IOptions<HandoverOptions> options,
        IRuntimePolicyProvider? policies = null)
    {
        _legalVerifications = legalVerifications;
        _notificationRepo = notificationRepo;
        _notifications = notifications;
        _audit = audit;
        _random = random;
        _tx = tx;
        _clock = clock;
        _options = options.Value;
        _policies = policies;
    }

    public async Task<LegalVerifierAssignmentResult> AssignForSubmissionAsync(
        HandoverRequest request,
        string? submissionNote,
        int? actorUserId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (_tx.HasActiveTransaction)
        {
            return await AssignCoreAsync(request, submissionNote, actorUserId, ct);
        }

        try
        {
            return await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(
                token => AssignCoreAsync(request, submissionNote, actorUserId, token),
                IsolationLevel.Serializable,
                ct));
        }
        catch (BusinessRuleException ex) when (ex.Code == NoEligibleLegalVerifierCode)
        {
            await RecordAssignmentFailedAsync(request.RequestId, actorUserId, ct);
            throw;
        }
    }

    public async Task RecordAssignmentFailedAsync(
        int requestId,
        int? actorUserId,
        CancellationToken ct = default)
    {
        if (_tx.HasActiveTransaction)
        {
            await RecordAssignmentFailedCoreAsync(requestId, actorUserId, ct);
            return;
        }

        await _tx.ExecuteAsync(
            token => RecordAssignmentFailedCoreAsync(requestId, actorUserId, token),
            IsolationLevel.ReadCommitted,
            ct);
    }

    private async Task<LegalVerifierAssignmentResult> AssignCoreAsync(
        HandoverRequest request,
        string? submissionNote,
        int? actorUserId,
        CancellationToken ct)
    {
        var now = _clock.UtcNow;
        var legalMaxActiveCases = _policies is not null
            ? (await _policies.GetHandoverPolicyAsync(ct)).LegalMaxActiveCases
            : _options.LegalMaxActiveCases;
        var maxRound = await _legalVerifications.GetMaxRoundAsync(request.RequestId, ct);
        var nextRound = maxRound + 1;

        int verifierId;
        string verifierEmail;
        string verifierName;
        VerifierAssignmentMethod method;
        int? candidatePoolSize;

        VerifierCandidateSnapshot? retained = null;
        if (nextRound > 1)
        {
            var previous = await _legalVerifications.GetLatestByRequestAsync(request.RequestId, ct);
            if (previous is not null)
            {
                var snapshot = await _legalVerifications.GetCandidateSnapshotAsync(
                    previous.VerifierId, request.VaultId, now, ct);

                if (LegalVerifierEligibilityRules.Evaluate(snapshot, legalMaxActiveCases, now).IsEligible)
                {
                    retained = snapshot;
                }
            }
        }

        if (retained is not null)
        {
            verifierId = retained.UserId;
            verifierEmail = retained.Email;
            verifierName = retained.FullName;
            method = VerifierAssignmentMethod.PreviousRoundRetained;
            candidatePoolSize = null;
        }
        else
        {
            var candidates = await _legalVerifications.GetEligibleCandidatesAsync(
                request.VaultId, legalMaxActiveCases, now, ct);

            if (candidates.Count == 0)
            {
                throw new BusinessRuleException(
                    "No eligible legal verifier is currently available for this vault.",
                    NoEligibleLegalVerifierCode);
            }

            var index = _random.NextInt(0, candidates.Count);
            var selected = candidates[index];
            LegalVerifierEligibilityRules.EnsureEligible(selected, legalMaxActiveCases, now);

            verifierId = selected.UserId;
            verifierEmail = selected.Email;
            verifierName = selected.FullName;
            method = VerifierAssignmentMethod.SystemRandom;
            candidatePoolSize = candidates.Count;
        }

        var verification = new LegalVerification
        {
            RequestId = request.RequestId,
            VerifierId = verifierId,
            Round = nextRound,
            Status = LegalVerificationStatus.Pending,
            SubmissionNote = TextUtil.TruncateOrNull(submissionNote?.Trim(), 1000),
            AssignmentMethod = method,
            CandidatePoolSize = candidatePoolSize,
            AssignedByUserId = null,
            SubmittedAt = now,
        };

        _legalVerifications.Add(verification);
        await _tx.SaveChangesAsync(ct);

        _audit.Record(
            AuditActions.LegalVerifierAssigned,
            actorUserId,
            AuditResults.Success,
            "LegalVerification",
            verification.VerificationId);

        return new LegalVerifierAssignmentResult(verification, verifierEmail, verifierName);
    }

    private async Task RecordAssignmentFailedCoreAsync(int requestId, int? actorUserId, CancellationToken ct)
    {
        _audit.Record(
            AuditActions.LegalVerifierAssignmentFailed,
            actorUserId,
            AuditResults.Failure,
            "HandoverRequest",
            requestId);

        var adminIds = await _notificationRepo.GetActiveUserIdsByRoleAsync(RoleNames.Admin, ct);
        if (adminIds.Count > 0)
        {
            _notifications.AddInAppMany(
                adminIds,
                "LegalVerifierAssignmentFailed",
                "Legal verifier assignment failed",
                $"No eligible legal verifier was found for handover case #{requestId}. Manual admin intervention is required.",
                "HandoverRequest",
                requestId);
        }
    }
}
