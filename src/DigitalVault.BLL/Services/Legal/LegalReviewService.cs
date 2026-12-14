using System.Data;
using System.Security.Cryptography;
using System.Text;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.DTOs.Common;
using DigitalVault.BLL.DTOs.Handover;
using DigitalVault.BLL.DTOs.Legal;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Mapping;
using DigitalVault.BLL.Rules;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.BLL.Services.Handover;
using DigitalVault.BLL.Workflow;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.FileStore;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.Extensions.Options;

namespace DigitalVault.BLL.Services.Legal;

public sealed class LegalReviewService : ILegalReviewService
{
    public const string CannotApproveCode = "CANNOT_APPROVE";
    public const string InvalidStateCode = "HANDOVER_INVALID_STATE";
    private const string DocumentEncryptionPurpose = "handover-document";
    private const string LegalDetailViewedAction = "Legal.DetailViewed";
    private const string LegalDocumentsListedAction = "Legal.DocumentsListed";
    private const string LegalDocumentSignatureVerifiedAction = "Legal.DocumentSignatureVerified";

    private readonly IHandoverRequestRepository _handoverRequests;
    private readonly ILegalVerificationRepository _legalVerifications;
    private readonly IVaultRepository _vaults;
    private readonly ISigningKeyService _signingKeyService;
    private readonly ISignatureService _signatureService;
    private readonly ICaseAccessService _caseAccess;
    private readonly IEncryptionService _encryption;
    private readonly IFileStorage _files;
    private readonly INotificationService _notifications;
    private readonly IAuditService _audit;
    private readonly ITransactionManager _tx;
    private readonly IEmailDispatcher _emailDispatcher;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;
    private readonly HandoverOptions _handoverOptions;
    private readonly IHandoverRealtimeNotifier _realtime;
    private readonly IRuntimePolicyProvider? _policies;

    public LegalReviewService(
        IHandoverRequestRepository handoverRequests,
        ILegalVerificationRepository legalVerifications,
        IVaultRepository vaults,
        ISigningKeyService signingKeyService,
        ISignatureService signatureService,
        ICaseAccessService caseAccess,
        IEncryptionService encryption,
        IFileStorage files,
        INotificationService notifications,
        IAuditService audit,
        ITransactionManager tx,
        IEmailDispatcher emailDispatcher,
        ICurrentUser currentUser,
        IClock clock,
        IOptions<HandoverOptions> handoverOptions,
        IHandoverRealtimeNotifier? realtime = null,
        IRuntimePolicyProvider? policies = null)
    {
        _handoverRequests = handoverRequests;
        _legalVerifications = legalVerifications;
        _vaults = vaults;
        _signingKeyService = signingKeyService;
        _signatureService = signatureService;
        _caseAccess = caseAccess;
        _encryption = encryption;
        _files = files;
        _notifications = notifications;
        _audit = audit;
        _tx = tx;
        _emailDispatcher = emailDispatcher;
        _currentUser = currentUser;
        _clock = clock;
        _handoverOptions = handoverOptions.Value;
        _realtime = realtime ?? NullHandoverRealtimeNotifier.Instance;
        _policies = policies;
    }

    public async Task<PagedResult<LegalCaseSummaryDto>> GetAssignedCasesAsync(
        string? status, int page, int pageSize, CancellationToken ct = default)
    {
        var actorId = RequireUserId();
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

        var (items, totalCount) = await _handoverRequests.ListByVerifierAsync(actorId, parsedStatus, safePage, safeSize, ct);
        var dtos = items.Select(r => r.ToLegalSummaryDto(actorId)).ToList();
        return new PagedResult<LegalCaseSummaryDto>(dtos, safePage, safeSize, totalCount);
    }

    public async Task<LegalCaseDetailDto> GetCaseDetailAsync(int caseId, CancellationToken ct = default)
    {
        var actorId = RequireUserId();
        var handover = await _handoverRequests.GetDetailForLegalVerifierAsync(caseId, actorId, ct);
        if (handover is null)
        {
            await _caseAccess.RecordDeniedAuditAsync(LegalDetailViewedAction, actorId, caseId, ct);
            throw new NotFoundException("The requested handover case was not found.");
        }

        return handover.ToLegalDetailDto(actorId);
    }

    public async Task<IReadOnlyList<HandoverDocumentDto>> GetDocumentsAsync(int caseId, CancellationToken ct = default)
    {
        var actorId = RequireUserId();
        await EnsureAssignedToAnyRoundAsync(caseId, actorId, LegalDocumentsListedAction, ct);

        var docs = await _handoverRequests.ListDocumentsAsync(caseId, ct);
        return docs.Select(d => d.ToDto()).ToList();
    }

    public async Task<HandoverFileDownloadDto> DownloadDocumentAsync(
        int caseId, int documentId, CancellationToken ct = default)
    {
        var actorId = RequireUserId();
        await EnsureAssignedToAnyRoundAsync(caseId, actorId, AuditActions.HandoverDocumentDownloaded, ct);

        var (doc, plainBytes) = await ReadAndDecryptDocumentAsync(caseId, documentId, verifyHashStrict: true, ct);

        await _tx.ExecuteAsync(_ =>
        {
            _audit.Record(
                AuditActions.HandoverDocumentDownloaded,
                actorId,
                AuditResults.Success,
                "HandoverDocument",
                doc.HandoverDocumentId);
            return Task.CompletedTask;
        }, IsolationLevel.ReadCommitted, ct);

        var safeFileName = SanitizeDownloadFileName(doc.FileName);
        return new HandoverFileDownloadDto(plainBytes, safeFileName, doc.FileType);
    }

    public async Task<VerifySignatureResultDto> VerifyDocumentSignatureAsync(
        int caseId, int documentId, CancellationToken ct = default)
    {
        var actorId = RequireUserId();
        await EnsureAssignedToAnyRoundAsync(caseId, actorId, LegalDocumentSignatureVerifiedAction, ct);

        var (doc, plainBytes) = await ReadAndDecryptDocumentAsync(caseId, documentId, verifyHashStrict: false, ct);

        var result = await _signatureService.VerifyDocumentSignatureAsync(
            plainBytes,
            doc.FileName,
            doc.FileType,
            doc.Sha256,
            doc.DocumentType.ToString(),
            ct);

        await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
        {
            var trackedDoc = await _handoverRequests.GetDocumentForRequestAsync(caseId, documentId, token)
                ?? throw new NotFoundException("The requested handover document was not found.");

            trackedDoc.LastVerifiedValid = result.Valid;
            trackedDoc.LastVerifiedSigner = TextUtil.TruncateOrNull(result.Signer, 200);
            trackedDoc.LastVerifiedAlgorithm = TextUtil.TruncateOrNull(result.Algorithm, 50);
            trackedDoc.LastVerifiedAt = result.VerifiedAt;
            trackedDoc.LastVerifiedProvider = TextUtil.TruncateOrNull(result.Provider, 100);

            _audit.Record(
                LegalDocumentSignatureVerifiedAction,
                actorId,
                AuditResults.Success,
                "HandoverDocument",
                trackedDoc.HandoverDocumentId);

            await _tx.SaveChangesAsync(token);
            return true;
        }, IsolationLevel.ReadCommitted, ct));

        return result;
    }

    public async Task<LegalDecisionResultDto> ApproveAsync(
        int caseId, ApproveCaseRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actorId = RequireUserId();
        var expectedVersion = ParseOptionalVersion(request.Version);
        var comment = TextUtil.TruncateOrNull(request.Comment?.Trim(), 2000);
        var maxAttempts = expectedVersion.HasValue ? 1 : 3;

        var outcome = await ConcurrencyRetry.RunAsync(maxAttempts, _ => _tx.ExecuteAsync(async token =>
        {
            var now = _clock.UtcNow;
            var (handover, latestVerification) = await LoadForCurrentRoundDecisionAsync(
                caseId, actorId, expectedVersion, HandoverAction.VerifierApprove, token);

            if (handover is null || latestVerification is null)
            {
                return (Denied: true, Result: (LegalDecisionResultDto?)null, Emails: new List<EmailMessage>());
            }

            var approvedStatus = HandoverStateMachine.EnsureCanTransition(handover.Status, HandoverAction.VerifierApprove);

            if (!await _handoverRequests.HasActiveEvidenceAsync(caseId, token))
            {
                throw new BusinessRuleException(
                    "The case has no evidence document, so it cannot be approved.",
                    HandoverStateMachine.EvidenceRequiredCode);
            }

            var activeDeathCert = await _handoverRequests.GetActiveDeathCertificateAsync(caseId, token);

            var activeAllocations = await _vaults.GetActiveAllocationsForVaultAsync(handover.VaultId, token);
            if (activeAllocations.Count == 0)
            {
                throw new BusinessRuleException(
                    "Cannot approve handover case because the vault has no active beneficiary allocations.",
                    CannotApproveCode);
            }

            var signature = await _signingKeyService.SignApprovalAsync(
                handover.RequestId,
                handover.CaseNumber,
                latestVerification.VerificationId,
                latestVerification.Round,
                activeDeathCert?.Sha256,
                actorId,
                now,
                token);

            latestVerification.Status = LegalVerificationStatus.Approved;
            latestVerification.Comment = comment;
            latestVerification.ReviewedAt = now;

            var fromStatus = handover.Status;
            handover.Status = approvedStatus;

            _handoverRequests.AddStatusHistory(new HandoverStatusHistory
            {
                RequestId = handover.RequestId,
                FromStatus = fromStatus,
                ToStatus = approvedStatus,
                Action = nameof(HandoverAction.VerifierApprove),
                ActorUserId = actorId,
                ActorRole = RoleNames.LegalVerifier,
                Reason = comment ?? "Legal verification approved.",
                OccurredAt = now,
            });

            await _tx.SaveChangesAsync(token);

            _audit.Record(AuditActions.LegalApproved, actorId, AuditResults.Success, "HandoverRequest", handover.RequestId);
            _audit.Record(AuditActions.LegalSigned, actorId, AuditResults.Success, "DigitalSignature", signature.SignatureId);

            var emails = new List<EmailMessage>();
            const int grantsCreated = 0;
            var coolingOffHours = _policies is not null
                ? (await _policies.GetHandoverPolicyAsync(token)).CoolingOffHours
                : _handoverOptions.CoolingOffHours;
            AddApprovedNotifications(handover, coolingOffHours, emails);

            var dto = new LegalDecisionResultDto(
                CaseId: handover.RequestId,
                CaseNumber: handover.CaseNumber,
                VerificationId: latestVerification.VerificationId,
                Round: latestVerification.Round,
                VerificationStatus: latestVerification.Status.ToString(),
                CaseStatus: handover.Status.ToString(),
                VaultStatus: handover.Vault.Status.ToString(),
                Comment: latestVerification.Comment,
                DecidedAt: now,
                ReleasedAt: handover.ReleasedAt,
                GrantsCreated: grantsCreated,
                Version: handover.ConcurrencyStamp,
                Signature: signature.ToSummaryDto());

            return (Denied: false, Result: (LegalDecisionResultDto?)dto, Emails: emails);
        }, IsolationLevel.Serializable, ct));

        if (outcome.Denied)
        {
            await _caseAccess.RecordDeniedAuditAsync(AuditActions.LegalApproved, actorId, caseId, ct);
            throw new NotFoundException("The requested handover case was not found.");
        }

        EnqueueEmails(outcome.Emails);
        await NotifyStatusChangedAsync(outcome.Result!, ct);
        return outcome.Result!;
    }

    public async Task<LegalDecisionResultDto> RejectAsync(
        int caseId, RejectCaseRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actorId = RequireUserId();
        var comment = RequireComment(request.Comment);
        var expectedVersion = ParseOptionalVersion(request.Version);
        var maxAttempts = expectedVersion.HasValue ? 1 : 3;

        var outcome = await ConcurrencyRetry.RunAsync(maxAttempts, _ => _tx.ExecuteAsync(async token =>
        {
            var now = _clock.UtcNow;
            var (handover, latestVerification) = await LoadForCurrentRoundDecisionAsync(
                caseId, actorId, expectedVersion, HandoverAction.VerifierReject, token);

            if (handover is null || latestVerification is null)
            {
                return (Denied: true, Result: (LegalDecisionResultDto?)null, Emails: new List<EmailMessage>());
            }

            var nextStatus = HandoverStateMachine.EnsureCanTransition(handover.Status, HandoverAction.VerifierReject);

            latestVerification.Status = LegalVerificationStatus.Rejected;
            latestVerification.Comment = comment;
            latestVerification.ReviewedAt = now;

            var fromStatus = handover.Status;
            handover.Status = nextStatus;
            handover.Vault.Status = VaultStatus.Active;

            _handoverRequests.AddStatusHistory(new HandoverStatusHistory
            {
                RequestId = handover.RequestId,
                FromStatus = fromStatus,
                ToStatus = nextStatus,
                Action = nameof(HandoverAction.VerifierReject),
                ActorUserId = actorId,
                ActorRole = RoleNames.LegalVerifier,
                Reason = comment,
                OccurredAt = now,
            });

            _audit.Record(AuditActions.LegalRejected, actorId, AuditResults.Success, "HandoverRequest", handover.RequestId);

            var emails = new List<EmailMessage>();
            var executorMsg = $"Handover case {handover.CaseNumber} for vault '{handover.Vault.VaultName}' was rejected by legal review. Reason: {comment}";
            if (handover.ExecutorId.HasValue)
            {
                _notifications.AddInApp(
                    handover.ExecutorId.Value,
                    "LegalRejected",
                    "Handover case rejected",
                    executorMsg,
                    "HandoverRequest",
                    handover.RequestId);

                if (!string.IsNullOrWhiteSpace(handover.Executor?.Email))
                {
                    emails.Add(_notifications.CreateEmail(
                        handover.Executor.Email,
                        $"Handover case {handover.CaseNumber} rejected",
                        executorMsg));
                }
            }

            var ownerMsg = $"Handover case {handover.CaseNumber} for vault '{handover.Vault.VaultName}' was rejected by legal review and your vault has been restored to Active status.";
            _notifications.AddInApp(
                handover.Vault.OwnerId,
                "LegalRejected",
                "Handover case rejected",
                ownerMsg,
                "HandoverRequest",
                handover.RequestId);

            if (!string.IsNullOrWhiteSpace(handover.Vault.Owner?.Email))
            {
                emails.Add(_notifications.CreateEmail(
                    handover.Vault.Owner.Email,
                    $"Handover case {handover.CaseNumber} rejected",
                    ownerMsg));
            }

            await _tx.SaveChangesAsync(token);

            var dto = new LegalDecisionResultDto(
                CaseId: handover.RequestId,
                CaseNumber: handover.CaseNumber,
                VerificationId: latestVerification.VerificationId,
                Round: latestVerification.Round,
                VerificationStatus: latestVerification.Status.ToString(),
                CaseStatus: handover.Status.ToString(),
                VaultStatus: handover.Vault.Status.ToString(),
                Comment: latestVerification.Comment,
                DecidedAt: now,
                ReleasedAt: handover.ReleasedAt,
                GrantsCreated: 0,
                Version: handover.ConcurrencyStamp,
                Signature: null);

            return (Denied: false, Result: (LegalDecisionResultDto?)dto, Emails: emails);
        }, IsolationLevel.Serializable, ct));

        if (outcome.Denied)
        {
            await _caseAccess.RecordDeniedAuditAsync(AuditActions.LegalRejected, actorId, caseId, ct);
            throw new NotFoundException("The requested handover case was not found.");
        }

        EnqueueEmails(outcome.Emails);
        await NotifyStatusChangedAsync(outcome.Result!, ct);
        return outcome.Result!;
    }

    public async Task<LegalDecisionResultDto> RequestAdditionalInfoAsync(
        int caseId, RequestAdditionalInfoRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actorId = RequireUserId();
        var comment = RequireComment(request.Comment);
        var expectedVersion = ParseOptionalVersion(request.Version);
        var maxAttempts = expectedVersion.HasValue ? 1 : 3;

        var outcome = await ConcurrencyRetry.RunAsync(maxAttempts, _ => _tx.ExecuteAsync(async token =>
        {
            var now = _clock.UtcNow;
            var (handover, latestVerification) = await LoadForCurrentRoundDecisionAsync(
                caseId, actorId, expectedVersion, HandoverAction.VerifierRequestInfo, token);

            if (handover is null || latestVerification is null)
            {
                return (Denied: true, Result: (LegalDecisionResultDto?)null, Emails: new List<EmailMessage>());
            }

            var nextStatus = HandoverStateMachine.EnsureCanTransition(handover.Status, HandoverAction.VerifierRequestInfo);

            latestVerification.Status = LegalVerificationStatus.Additional_Info;
            latestVerification.Comment = comment;
            latestVerification.ReviewedAt = now;

            var fromStatus = handover.Status;
            handover.Status = nextStatus;

            _handoverRequests.AddStatusHistory(new HandoverStatusHistory
            {
                RequestId = handover.RequestId,
                FromStatus = fromStatus,
                ToStatus = nextStatus,
                Action = nameof(HandoverAction.VerifierRequestInfo),
                ActorUserId = actorId,
                ActorRole = RoleNames.LegalVerifier,
                Reason = comment,
                OccurredAt = now,
            });

            _audit.Record(
                AuditActions.LegalAdditionalInfoRequested,
                actorId,
                AuditResults.Success,
                "HandoverRequest",
                handover.RequestId);

            var emails = new List<EmailMessage>();
            if (handover.ExecutorId.HasValue)
            {
                var msg = $"Legal review requested additional information for handover case {handover.CaseNumber} (vault '{handover.Vault.VaultName}'): {comment}";
                _notifications.AddInApp(
                    handover.ExecutorId.Value,
                    "LegalAdditionalInfoRequested",
                    "Additional information requested",
                    msg,
                    "HandoverRequest",
                    handover.RequestId);

                if (!string.IsNullOrWhiteSpace(handover.Executor?.Email))
                {
                    emails.Add(_notifications.CreateEmail(
                        handover.Executor.Email,
                        $"Additional information requested for handover case {handover.CaseNumber}",
                        msg));
                }
            }

            await _tx.SaveChangesAsync(token);

            var dto = new LegalDecisionResultDto(
                CaseId: handover.RequestId,
                CaseNumber: handover.CaseNumber,
                VerificationId: latestVerification.VerificationId,
                Round: latestVerification.Round,
                VerificationStatus: latestVerification.Status.ToString(),
                CaseStatus: handover.Status.ToString(),
                VaultStatus: handover.Vault.Status.ToString(),
                Comment: latestVerification.Comment,
                DecidedAt: now,
                ReleasedAt: handover.ReleasedAt,
                GrantsCreated: 0,
                Version: handover.ConcurrencyStamp,
                Signature: null);

            return (Denied: false, Result: (LegalDecisionResultDto?)dto, Emails: emails);
        }, IsolationLevel.Serializable, ct));

        if (outcome.Denied)
        {
            await _caseAccess.RecordDeniedAuditAsync(AuditActions.LegalAdditionalInfoRequested, actorId, caseId, ct);
            throw new NotFoundException("The requested handover case was not found.");
        }

        EnqueueEmails(outcome.Emails);
        await NotifyStatusChangedAsync(outcome.Result!, ct);
        return outcome.Result!;
    }

    public async Task<PagedResult<LegalHistoryItemDto>> GetHistoryAsync(
        string? decision, int page, int pageSize, CancellationToken ct = default)
    {
        var actorId = RequireUserId();
        LegalVerificationStatus? parsedDecision = null;
        if (!string.IsNullOrWhiteSpace(decision))
        {
            var trimmed = decision.Trim();
            if (int.TryParse(trimmed, out _)
                || !Enum.TryParse<LegalVerificationStatus>(trimmed, ignoreCase: true, out var parsed)
                || !Enum.IsDefined(parsed)
                || parsed == LegalVerificationStatus.Pending)
            {
                throw new ValidationException(
                    "One or more validation errors occurred.",
                    new Dictionary<string, string[]> { ["decision"] = ["Invalid legal verification decision filter."] });
            }

            parsedDecision = parsed;
        }

        var safePage = page < 1 ? 1 : page;
        var safeSize = pageSize < 1 ? 20 : pageSize > 100 ? 100 : pageSize;

        var (items, totalCount) = await _legalVerifications.ListHistoryByVerifierAsync(
            actorId, parsedDecision, safePage, safeSize, ct);
        var dtos = items.Select(v => v.ToHistoryItemDto()).ToList();
        return new PagedResult<LegalHistoryItemDto>(dtos, safePage, safeSize, totalCount);
    }

    private async Task<(HandoverRequest? Handover, LegalVerification? LatestVerification)> LoadForCurrentRoundDecisionAsync(
        int caseId,
        int actorId,
        Guid? expectedVersion,
        HandoverAction action,
        CancellationToken ct)
    {
        var handover = await _handoverRequests.GetByIdForLegalDecisionAsync(caseId, ct);
        var latestVerification = handover?.LegalVerifications
            .OrderByDescending(v => v.Round)
            .FirstOrDefault();

        if (handover is null || latestVerification is null || latestVerification.VerifierId != actorId)
        {
            return (null, null);
        }

        if (expectedVersion.HasValue)
        {
            if (handover.ConcurrencyStamp != expectedVersion.Value)
            {
                throw new ConflictException(
                    "The handover case was modified by another user. Reload and try again.",
                    ConcurrencyRetry.ConflictCode);
            }

            _handoverRequests.SetExpectedConcurrencyStamp(handover, expectedVersion.Value);
        }

        HandoverStateMachine.EnsureCanTransition(handover.Status, action);
        if (latestVerification.Status != LegalVerificationStatus.Pending)
        {
            throw new ConflictException(
                "The current legal verification round is not pending.",
                InvalidStateCode);
        }

        return (handover, latestVerification);
    }

    private async Task EnsureAssignedToAnyRoundAsync(
        int caseId, int actorId, string deniedAuditAction, CancellationToken ct)
    {
        var handover = await _handoverRequests.GetForLegalAccessAsync(caseId, actorId, ct);
        if (handover is null || !handover.LegalVerifications.Any(v => v.VerifierId == actorId))
        {
            await _caseAccess.RecordDeniedAuditAsync(deniedAuditAction, actorId, caseId, ct);
            throw new NotFoundException("The requested handover case was not found.");
        }
    }

    private async Task<(HandoverDocument Document, byte[] Content)> ReadAndDecryptDocumentAsync(
        int caseId, int documentId, bool verifyHashStrict, CancellationToken ct)
    {
        var doc = await _handoverRequests.GetDocumentForRequestAsync(caseId, documentId, ct)
            ?? throw new NotFoundException("The requested handover document was not found.");

        var cipherBytes = await _files.GetAsync(doc.StoragePath, ct)
            ?? throw new DataStoreException();

        byte[] plainBytes;
        try
        {
            // Must use doc.UploadedBy to match the AAD used when the blob was encrypted.
            plainBytes = _encryption.Decrypt(cipherBytes, doc.UploadedBy, DocumentEncryptionPurpose);
        }
        catch (CryptographicException ex)
        {
            throw new DataStoreException(ex);
        }

        if (verifyHashStrict)
        {
            var actualSha256 = FileValidationRules.ComputeSha256Hex(plainBytes);
            if (!string.Equals(actualSha256, doc.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new DataStoreException();
            }
        }

        return (doc, plainBytes);
    }

    private void AddApprovedNotifications(HandoverRequest handover, int coolingOffHours, List<EmailMessage> emails)
    {
        var msg = coolingOffHours > 0
            ? $"Handover case {handover.CaseNumber} for vault '{handover.Vault.VaultName}' has been legally approved and may be released by the executor after the cooling-off period."
            : $"Handover case {handover.CaseNumber} for vault '{handover.Vault.VaultName}' has been legally approved and is ready for executor release.";
        if (handover.ExecutorId.HasValue)
        {
            _notifications.AddInApp(
                handover.ExecutorId.Value,
                "HandoverApproved",
                "Handover case approved",
                msg,
                "HandoverRequest",
                handover.RequestId);

            if (!string.IsNullOrWhiteSpace(handover.Executor?.Email))
            {
                emails.Add(_notifications.CreateEmail(
                    handover.Executor.Email,
                    $"Handover case {handover.CaseNumber} approved",
                    msg));
            }
        }

        _notifications.AddInApp(
            handover.Vault.OwnerId,
            "HandoverApproved",
            "Handover case approved",
            msg,
            "HandoverRequest",
            handover.RequestId);

        if (!string.IsNullOrWhiteSpace(handover.Vault.Owner?.Email))
        {
            emails.Add(_notifications.CreateEmail(
                handover.Vault.Owner.Email,
                $"Handover case {handover.CaseNumber} approved",
                msg));
        }
    }

    private static string RequireComment(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new ValidationException(
                "One or more validation errors occurred.",
                new Dictionary<string, string[]> { ["comment"] = ["Comment is required."] });
        }

        return TextUtil.Truncate(raw.Trim(), 2000);
    }

    private static Guid? ParseOptionalVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        if (!Guid.TryParse(raw.Trim(), out var parsed))
        {
            throw new ValidationException(
                "One or more validation errors occurred.",
                new Dictionary<string, string[]> { ["version"] = ["Version must be a valid GUID."] });
        }

        return parsed;
    }

    private static string SanitizeDownloadFileName(string? rawName)
    {
        var name = Path.GetFileName(rawName?.Trim() ?? string.Empty);
        if (string.IsNullOrWhiteSpace(name))
        {
            return "document";
        }

        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name)
        {
            if (char.IsControl(ch) || ch is '"' or '\'' or '/' or '\\' || Array.IndexOf(invalid, ch) >= 0)
            {
                sb.Append('_');
            }
            else
            {
                sb.Append(ch);
            }
        }

        var sanitized = sb.ToString().Trim(' ', '.');
        return string.IsNullOrWhiteSpace(sanitized) ? "document" : sanitized;
    }

    private int RequireUserId()
        => _currentUser.UserId ?? throw new ForbiddenException("Authenticated user context is missing.");

    private void EnqueueEmails(IReadOnlyList<EmailMessage> emails)
    {
        foreach (var email in emails)
        {
            _emailDispatcher.Enqueue(email);
        }
    }

    private Task NotifyStatusChangedAsync(LegalDecisionResultDto result, CancellationToken ct)
        => _realtime.NotifyCaseStatusChangedAsync(result.CaseId, result.CaseStatus, result.Version, ct);
}
