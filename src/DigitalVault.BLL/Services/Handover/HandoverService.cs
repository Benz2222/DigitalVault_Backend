using System.Data;
using System.Security.Cryptography;
using System.Text;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.DTOs.Common;
using DigitalVault.BLL.DTOs.Handover;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Mapping;
using DigitalVault.BLL.Rules;
using DigitalVault.BLL.Security;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.BLL.Services.Legal;
using DigitalVault.BLL.Workflow;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.FileStore;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.Extensions.Options;

namespace DigitalVault.BLL.Services.Handover;

public sealed class HandoverService : IHandoverService
{
    private const int ExpirationBatchSize = 50;
    private const string DocumentEncryptionPurpose = "handover-document";
    private const string VaultInstructionsPurpose = "vault-handover-instructions";
    private const string AssetInstructionsFallbackPurpose = "asset-handover-instructions";

    private readonly IHandoverRequestRepository _handoverRequests;
    private readonly IVaultRepository _vaults;
    private readonly IExecutorAssignmentRepository _assignments;
    private readonly ILegalVerificationRepository _legalVerifications;
    private readonly INotificationRepository _notificationRepo;
    private readonly ICaseAccessService _caseAccess;
    private readonly IExecutorSelectionService _selection;
    private readonly ILegalVerifierAssignmentService _verifierAssignment;
    private readonly IEncryptionService _encryption;
    private readonly AssetSecretProtector _protector;
    private readonly IFileStorage _files;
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
    private readonly IProofOfLifeRepository? _proofOfLife;

    public HandoverService(
        IHandoverRequestRepository handoverRequests,
        IVaultRepository vaults,
        IExecutorAssignmentRepository assignments,
        ILegalVerificationRepository legalVerifications,
        INotificationRepository notificationRepo,
        ICaseAccessService caseAccess,
        IExecutorSelectionService selection,
        ILegalVerifierAssignmentService verifierAssignment,
        IEncryptionService encryption,
        AssetSecretProtector protector,
        IFileStorage files,
        INotificationService notifications,
        IAuditService audit,
        ITransactionManager tx,
        IEmailDispatcher emailDispatcher,
        ICurrentUser currentUser,
        IRandomProvider random,
        IClock clock,
        IOptions<HandoverOptions> handoverOptions,
        IHandoverRealtimeNotifier? realtime = null,
        IRuntimePolicyProvider? policies = null,
        IProofOfLifeRepository? proofOfLife = null)
    {
        _proofOfLife = proofOfLife;
        _handoverRequests = handoverRequests;
        _vaults = vaults;
        _assignments = assignments;
        _legalVerifications = legalVerifications;
        _notificationRepo = notificationRepo;
        _caseAccess = caseAccess;
        _selection = selection;
        _verifierAssignment = verifierAssignment;
        _encryption = encryption;
        _protector = protector;
        _files = files;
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

    public async Task<HandoverCaseSummaryDto> OpenByExecutorAsync(int assignmentId, CancellationToken ct = default)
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
                    "A handover case cannot be opened because this vault is closed.",
                    "VAULT_CLOSED");
            }

            if (assignment.Status != ExecutorAssignmentStatus.Active)
            {
                throw new ConflictException(
                    "Only an active executor assignment can open a handover case.",
                    "EXECUTOR_INVALID_STATE");
            }

            await EnsureExecutorStillEligibleAsync(actorId, assignment.VaultId, now, token);

            if (assignment.Vault.Status != VaultStatus.Active)
            {
                throw new ConflictException(
                    $"A handover case cannot be opened when the vault is in status '{assignment.Vault.Status}'.",
                    "VAULT_INVALID_STATE");
            }

            if (await _handoverRequests.HasOpenForVaultAsync(assignment.VaultId, token))
            {
                throw new ConflictException(
                    "An open handover case already exists for this vault.",
                    "HANDOVER_ALREADY_OPEN");
            }

            var initialStatus = HandoverStateMachine.EnsureCanOpen(HandoverAction.OpenCollectingEvidence);
            var caseNumber = await GenerateUniqueCaseNumberAsync(now, token);

            var handover = new HandoverRequest
            {
                VaultId = assignment.VaultId,
                Vault = assignment.Vault,
                ExecutorId = actorId,
                CaseNumber = caseNumber,
                OpenedByUserId = actorId,
                RequestType = HandoverRequestType.ExecutorReport,
                Status = initialStatus,
                InitiatedAt = now,
                ExecutorAcceptDeadline = null,
            };

            _handoverRequests.Add(handover);
            assignment.Vault.Status = VaultStatus.UnderHandover;
            await _tx.SaveChangesAsync(token);

            _handoverRequests.AddStatusHistory(new HandoverStatusHistory
            {
                RequestId = handover.RequestId,
                FromStatus = null,
                ToStatus = initialStatus,
                Action = nameof(HandoverAction.OpenCollectingEvidence),
                ActorUserId = actorId,
                ActorRole = RoleNames.Executor,
                Reason = "Handover case opened by assigned executor.",
                OccurredAt = now,
            });

            _audit.Record(AuditActions.HandoverOpened, actorId, AuditResults.Success, "HandoverRequest", handover.RequestId);

            var emails = new List<EmailMessage>();
            var ownerMsg = $"Executor has initiated handover case {handover.CaseNumber} for your vault '{assignment.Vault.VaultName}'. " +
                           "If you are safe and this handover should not proceed, please log in immediately and halt the case.";

            _notifications.AddInApp(
                assignment.Vault.OwnerId,
                "HandoverOpened",
                "Handover case initiated",
                ownerMsg,
                "HandoverRequest",
                handover.RequestId);

            if (!string.IsNullOrWhiteSpace(assignment.Vault.Owner?.Email))
            {
                emails.Add(_notifications.CreateEmail(
                    assignment.Vault.Owner.Email,
                    $"Urgent: Handover case {handover.CaseNumber} opened",
                    ownerMsg));
            }

            _notifications.AddInApp(
                actorId,
                "HandoverOpened",
                "Handover case opened",
                $"Handover case {handover.CaseNumber} is open for vault '{assignment.Vault.VaultName}'. Please upload the death certificate and supporting documents.",
                "HandoverRequest",
                handover.RequestId);

            var dto = handover.ToSummaryDto(
                vaultName: assignment.Vault.VaultName,
                ownerId: assignment.Vault.OwnerId,
                ownerName: assignment.Vault.Owner?.FullName,
                executorName: assignment.Executor?.FullName);

            return (Dto: dto, Emails: emails);
        }, IsolationLevel.Serializable, ct));

        EnqueueEmails(outcome.Emails);
        await NotifyStatusChangedAsync(outcome.Dto, ct);
        return outcome.Dto;
    }

    public async Task<PagedResult<HandoverCaseSummaryDto>> GetExecutorCasesAsync(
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

        var (items, totalCount) = await _handoverRequests.ListByExecutorAsync(actorId, parsedStatus, safePage, safeSize, ct);
        var dtos = items.Select(r => r.ToSummaryDto()).ToList();
        return new PagedResult<HandoverCaseSummaryDto>(dtos, safePage, safeSize, totalCount);
    }

    public async Task<HandoverCaseDetailDto> GetExecutorCaseDetailAsync(int caseId, CancellationToken ct = default)
    {
        var actorId = RequireUserId();
        var handover = await _caseAccess.GetDetailForAssignedExecutorAsync(
            caseId,
            actorId,
            requireActiveAssignment: false,
            deniedAuditAction: "Handover.DetailViewed",
            ct: ct);

        var ownerId = handover.Vault.OwnerId;
        var vaultInstructions = DecryptVaultInstructions(handover.Vault.HandoverInstructionsEncrypted, ownerId, handover.VaultId);

        var casesByAssignmentId = handover.HandoverCases
            .GroupBy(c => c.AssignmentId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(c => c.HandoverId).First());

        var assets = handover.Vault.DigitalAssets
            .Where(a => a.Status == AssetStatus.Active)
            .OrderBy(a => a.AssetId)
            .Select(a =>
            {
                var assetInstructions = DecryptAssetInstructions(a, ownerId);
                var beneficiaries = a.BeneficiaryAssignments
                    .Where(ba => ba.Status == BeneficiaryAssignmentStatus.Active)
                    .OrderBy(ba => ba.AssignmentId)
                    .Select(ba =>
                    {
                        casesByAssignmentId.TryGetValue(ba.AssignmentId, out var hc);
                        return ba.ToProgressDto(hc);
                    })
                    .ToList();

                return new HandoverAssetProgressDto(
                    a.AssetId,
                    a.AssetName,
                    a.AssetType,
                    a.Description,
                    a.Status.ToString(),
                    assetInstructions,
                    beneficiaries);
            })
            .ToList();

        var documents = handover.HandoverDocuments
            .OrderByDescending(d => d.CreatedAt)
            .ThenByDescending(d => d.HandoverDocumentId)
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

        var pol = _proofOfLife is null ? null : await _proofOfLife.GetAsync(ownerId, ct);

        return new HandoverCaseDetailDto(
            handover.RequestId,
            handover.CaseNumber,
            handover.VaultId,
            handover.Vault.VaultName,
            handover.Vault.Description,
            ownerId,
            handover.Vault.Owner?.FullName ?? string.Empty,
            handover.ExecutorId,
            handover.Executor?.FullName,
            handover.RequestType.ToString(),
            handover.Status.ToString(),
            vaultInstructions,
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
            currentVerifierName,
            pol?.LastPingAt,
            pol?.NextPingDue,
            pol?.Status.ToString(),
            pol is null ? null : OverdueDays(pol.NextPingDue, _clock.UtcNow));
    }

    private static int OverdueDays(DateTime dueAt, DateTime now)
        => now > dueAt ? (int)Math.Floor((now - dueAt).TotalDays) : 0;

    public async Task<HandoverCaseSummaryDto> AcceptCaseAsync(int caseId, CancellationToken ct = default)
    {
        var actorId = RequireUserId();
        await _caseAccess.GetForAssignedExecutorAsync(
            caseId, actorId, requireActiveAssignment: false, deniedAuditAction: AuditActions.HandoverAccepted, ct: ct);

        var outcome = await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
        {
            var now = _clock.UtcNow;
            var handover = await _handoverRequests.GetByIdForExecutorAsync(caseId, actorId, token)
                ?? throw new NotFoundException("The requested handover case was not found.");

            if (handover.Vault.Status == VaultStatus.Closed)
            {
                throw new ConflictException(
                    "This vault is closed and the handover case can no longer be accepted.",
                    "VAULT_CLOSED");
            }

            if (handover.Vault.Status is not (VaultStatus.UnderHandover or VaultStatus.Active))
            {
                throw new ConflictException(
                    $"The handover case cannot be accepted when the vault is in status '{handover.Vault.Status}'.",
                    "VAULT_INVALID_STATE");
            }

            var nextStatus = HandoverStateMachine.EnsureCanTransition(handover.Status, HandoverAction.ExecutorAccept);

            if (handover.ExecutorAcceptDeadline is not null && handover.ExecutorAcceptDeadline <= now)
            {
                throw new ConflictException(
                    "The acceptance deadline for this handover case has expired.",
                    "HANDOVER_ACCEPT_EXPIRED");
            }

            await EnsureExecutorStillEligibleAsync(actorId, handover.VaultId, now, token);

            var openAssignment = await _assignments.GetOpenByVaultAsync(handover.VaultId, token);
            if (openAssignment is null || openAssignment.ExecutorId != actorId)
            {
                throw new NotFoundException("The requested handover case was not found.");
            }

            if (openAssignment.Status == ExecutorAssignmentStatus.Pending)
            {
                openAssignment.Status = ExecutorAssignmentStatus.Active;
                openAssignment.RespondedAt = now;
            }

            var fromStatus = handover.Status;
            handover.Status = nextStatus;
            handover.ExecutorAcceptDeadline = null;

            _handoverRequests.AddStatusHistory(new HandoverStatusHistory
            {
                RequestId = handover.RequestId,
                FromStatus = fromStatus,
                ToStatus = nextStatus,
                Action = nameof(HandoverAction.ExecutorAccept),
                ActorUserId = actorId,
                ActorRole = RoleNames.Executor,
                Reason = "Executor accepted handover case.",
                OccurredAt = now,
            });

            _audit.Record(AuditActions.HandoverAccepted, actorId, AuditResults.Success, "HandoverRequest", handover.RequestId);

            var emails = new List<EmailMessage>();
            var msg = $"The assigned executor has accepted handover case {handover.CaseNumber} for vault '{handover.Vault.VaultName}'.";
            _notifications.AddInApp(
                handover.Vault.OwnerId,
                "HandoverAccepted",
                "Executor accepted handover case",
                msg,
                "HandoverRequest",
                handover.RequestId);

            if (!string.IsNullOrWhiteSpace(handover.Vault.Owner?.Email))
            {
                emails.Add(_notifications.CreateEmail(
                    handover.Vault.Owner.Email,
                    $"Handover case {handover.CaseNumber} accepted by executor",
                    msg));
            }

            await _tx.SaveChangesAsync(token);
            return (Dto: handover.ToSummaryDto(), Emails: emails);
        }, IsolationLevel.Serializable, ct));

        EnqueueEmails(outcome.Emails);
        await NotifyStatusChangedAsync(outcome.Dto, ct);
        return outcome.Dto;
    }

    public async Task<HandoverCaseSummaryDto> DeclineCaseAsync(
        int caseId, DeclineCaseRequest request, CancellationToken ct = default)
    {
        var actorId = RequireUserId();
        await _caseAccess.GetForAssignedExecutorAsync(
            caseId, actorId, requireActiveAssignment: false, deniedAuditAction: AuditActions.HandoverDeclined, ct: ct);

        var reason = TextUtil.TruncateOrNull(request.Reason.Trim(), 1000);

        var outcome = await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
        {
            var now = _clock.UtcNow;
            var handover = await _handoverRequests.GetByIdForExecutorAsync(caseId, actorId, token)
                ?? throw new NotFoundException("The requested handover case was not found.");

            HandoverStateMachine.EnsureCanTransition(handover.Status, HandoverAction.ExecutorDecline);

            if (handover.Vault.Status == VaultStatus.Closed)
            {
                throw new ConflictException(
                    "Cannot decline handover assignment because the vault is closed.",
                    "VAULT_CLOSED");
            }

            var openAssignment = await _assignments.GetOpenByVaultAsync(handover.VaultId, token);
            if (openAssignment is null || openAssignment.ExecutorId != actorId)
            {
                throw new NotFoundException("The requested handover case was not found.");
            }

            openAssignment.Status = ExecutorAssignmentStatus.Declined;
            openAssignment.RespondedAt ??= now;
            openAssignment.EndedAt = now;
            openAssignment.EndReason = TextUtil.TruncateOrNull(request.Reason.Trim(), 500);
            // Flush the declined assignment out of the filtered unique index before selecting a replacement.
            await _tx.SaveChangesAsync(token);

            _audit.Record(
                AuditActions.ExecutorDeclined,
                actorId,
                AuditResults.Success,
                "ExecutorAssignment",
                openAssignment.ExecutorAssignmentId);

            var emails = new List<EmailMessage>();
            var (replacement, selectionEmails) = await _selection.TryAssignRandomInTransactionAsync(
                handover.VaultId, "ExecutorDeclinedCase", actorId, token);
            emails.AddRange(selectionEmails);

            var fromStatus = handover.Status;
            handover.DeclineReason = reason;
            handover.DeclinedAt = now;

            if (replacement is not null)
            {
                var policy = await GetHandoverPolicyAsync(token);
                var nextStatus = HandoverStateMachine.EnsureCanTransition(fromStatus, HandoverAction.ExecutorDeclineReassign);
                handover.Status = nextStatus;
                handover.ExecutorId = replacement.ExecutorId;
                handover.ExecutorAcceptDeadline = replacement.AcceptDeadline ?? now.AddDays(policy.ExecutorAcceptSlaDays);

                _handoverRequests.AddStatusHistory(new HandoverStatusHistory
                {
                    RequestId = handover.RequestId,
                    FromStatus = fromStatus,
                    ToStatus = nextStatus,
                    Action = nameof(HandoverAction.ExecutorDeclineReassign),
                    ActorUserId = actorId,
                    ActorRole = RoleNames.Executor,
                    Reason = reason,
                    OccurredAt = now,
                });

                _notifications.AddInApp(
                    replacement.ExecutorId,
                    "HandoverOpened",
                    "Handover case awaiting acceptance",
                    $"Handover case {handover.CaseNumber} for vault '{handover.Vault.VaultName}' has been reassigned to you. Please respond by {handover.ExecutorAcceptDeadline:yyyy-MM-dd}.",
                    "HandoverRequest",
                    handover.RequestId);

                var ownerMsg = $"The previous executor declined handover case {handover.CaseNumber} for vault '{handover.Vault.VaultName}'. A replacement executor has been assigned.";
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
            }
            else
            {
                handover.ExecutorId = null;
                handover.ExecutorAcceptDeadline = null;

                _handoverRequests.AddStatusHistory(new HandoverStatusHistory
                {
                    RequestId = handover.RequestId,
                    FromStatus = fromStatus,
                    ToStatus = fromStatus,
                    Action = nameof(HandoverAction.ExecutorDecline),
                    ActorUserId = actorId,
                    ActorRole = RoleNames.Executor,
                    Reason = reason,
                    OccurredAt = now,
                });

                var ownerMsg = $"The executor declined handover case {handover.CaseNumber} for vault '{handover.Vault.VaultName}', and no eligible replacement executor is currently available.";
                _notifications.AddInApp(
                    handover.Vault.OwnerId,
                    "HandoverDeclined",
                    "Handover case declined",
                    ownerMsg,
                    "HandoverRequest",
                    handover.RequestId);

                if (!string.IsNullOrWhiteSpace(handover.Vault.Owner?.Email))
                {
                    emails.Add(_notifications.CreateEmail(
                        handover.Vault.Owner.Email,
                        $"Handover case {handover.CaseNumber} requires attention",
                        ownerMsg));
                }

                var adminIds = await _notificationRepo.GetActiveUserIdsByRoleAsync(RoleNames.Admin, token);
                if (adminIds.Count > 0)
                {
                    _notifications.AddInAppMany(
                        adminIds,
                        "HandoverReassignmentRequired",
                        "Handover case requires executor reassignment",
                        $"Executor declined handover case {handover.CaseNumber} (#{handover.RequestId}) and no eligible replacement was found.",
                        "HandoverRequest",
                        handover.RequestId);
                }
            }

            string? replacementExecutorName = replacement?.Executor?.FullName;
            if (replacement is not null && string.IsNullOrWhiteSpace(replacementExecutorName))
            {
                replacementExecutorName = (await _assignments.GetCandidateSnapshotAsync(
                    replacement.ExecutorId, handover.VaultId, now, token))?.FullName;
            }

            _audit.Record(AuditActions.HandoverDeclined, actorId, AuditResults.Success, "HandoverRequest", handover.RequestId);

            await _tx.SaveChangesAsync(token);
            return (Dto: handover.ToSummaryDto(executorName: replacementExecutorName), Emails: emails);
        }, IsolationLevel.Serializable, ct));

        EnqueueEmails(outcome.Emails);
        await NotifyStatusChangedAsync(outcome.Dto, ct);
        return outcome.Dto;
    }

    public Task<HandoverDocumentDto> UploadDeathCertificateAsync(
        int caseId, UploadHandoverDocumentRequest request, CancellationToken ct = default)
        => UploadDocumentCoreAsync(
            caseId,
            request,
            HandoverDocumentType.DeathCertificate,
            supersedeExistingDeathCertificate: true,
            AuditActions.HandoverDeathCertificateUploaded,
            ct);

    public async Task<HandoverDocumentDto> UploadDocumentAsync(
        int caseId, UploadHandoverDocumentRequest request, CancellationToken ct = default)
    {
        var actorId = RequireUserId();
        var preCheck = await _caseAccess.GetForAssignedExecutorAsync(
            caseId,
            actorId,
            requireActiveAssignment: true,
            deniedAuditAction: AuditActions.HandoverDocumentUploaded,
            ct: ct);

        if (!TryParseAdditionalDocumentType(request.DocumentType, out var docType))
        {
            throw new ValidationException(
                "One or more validation errors occurred.",
                new Dictionary<string, string[]>
                {
                    ["documentType"] = ["DocumentType must be SupportingEvidence or AdditionalInformation."],
                });
        }

        return await UploadValidatedAccessCoreAsync(
            preCheck,
            caseId,
            actorId,
            request,
            docType,
            supersedeExistingDeathCertificate: false,
            AuditActions.HandoverDocumentUploaded,
            ct);
    }

    public async Task<IReadOnlyList<HandoverDocumentDto>> GetExecutorDocumentsAsync(int caseId, CancellationToken ct = default)
    {
        var actorId = RequireUserId();
        await _caseAccess.GetForAssignedExecutorAsync(
            caseId,
            actorId,
            requireActiveAssignment: false,
            deniedAuditAction: "Handover.DocumentsListed",
            ct: ct);

        var docs = await _handoverRequests.ListDocumentsAsync(caseId, ct);
        return docs.Select(d => d.ToDto()).ToList();
    }

    public async Task<HandoverFileDownloadDto> DownloadExecutorDocumentAsync(
        int caseId, int documentId, CancellationToken ct = default)
    {
        var actorId = RequireUserId();
        await _caseAccess.GetForAssignedExecutorAsync(
            caseId,
            actorId,
            requireActiveAssignment: false,
            deniedAuditAction: AuditActions.HandoverDocumentDownloaded,
            ct: ct);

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

        var actualSha256 = FileValidationRules.ComputeSha256Hex(plainBytes);
        if (!string.Equals(actualSha256, doc.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new DataStoreException();
        }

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

    public async Task<HandoverCaseSummaryDto> SubmitForLegalReviewAsync(
        int caseId, SubmitHandoverRequest request, CancellationToken ct = default)
    {
        var actorId = RequireUserId();
        await _caseAccess.GetForAssignedExecutorAsync(
            caseId, actorId, requireActiveAssignment: true, deniedAuditAction: AuditActions.HandoverSubmitted, ct: ct);

        try
        {
            var outcome = await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
            {
                var now = _clock.UtcNow;
                var handover = await _handoverRequests.GetByIdForExecutorAsync(caseId, actorId, token)
                    ?? throw new NotFoundException("The requested handover case was not found.");

                var nextStatus = HandoverStateMachine.EnsureCanTransition(handover.Status, HandoverAction.SubmitForLegalReview);

                if (!await _handoverRequests.HasActiveEvidenceAsync(handover.RequestId, token))
                {
                    throw new BusinessRuleException(
                        "Upload at least one document (death certificate, supporting evidence or additional information) before submitting for legal review.",
                        HandoverStateMachine.EvidenceRequiredCode);
                }

                var assignmentResult = await _verifierAssignment.AssignForSubmissionAsync(
                    handover, request.Note, actorId, token);

                var fromStatus = handover.Status;
                handover.Status = nextStatus;
                handover.SubmittedAt = now;

                var note = TextUtil.TruncateOrNull(request.Note?.Trim(), 1000);
                _handoverRequests.AddStatusHistory(new HandoverStatusHistory
                {
                    RequestId = handover.RequestId,
                    FromStatus = fromStatus,
                    ToStatus = nextStatus,
                    Action = nameof(HandoverAction.SubmitForLegalReview),
                    ActorUserId = actorId,
                    ActorRole = RoleNames.Executor,
                    Reason = note,
                    OccurredAt = now,
                });

                _audit.Record(AuditActions.HandoverSubmitted, actorId, AuditResults.Success, "HandoverRequest", handover.RequestId);

                var emails = new List<EmailMessage>();
                var verifierMsg = $"Handover case {handover.CaseNumber} for vault '{handover.Vault.VaultName}' has been assigned to you for legal verification (Round {assignmentResult.Verification.Round}).";
                _notifications.AddInApp(
                    assignmentResult.Verification.VerifierId,
                    "LegalVerificationAssigned",
                    "New legal verification assigned",
                    verifierMsg,
                    "HandoverRequest",
                    handover.RequestId);

                if (!string.IsNullOrWhiteSpace(assignmentResult.VerifierEmail))
                {
                    emails.Add(_notifications.CreateEmail(
                        assignmentResult.VerifierEmail,
                        $"Handover case {handover.CaseNumber} assigned for legal verification",
                        verifierMsg));
                }

                var ownerMsg = $"Handover case {handover.CaseNumber} for vault '{handover.Vault.VaultName}' has been submitted for legal verification.";
                _notifications.AddInApp(
                    handover.Vault.OwnerId,
                    "HandoverSubmitted",
                    "Handover case submitted for legal review",
                    ownerMsg,
                    "HandoverRequest",
                    handover.RequestId);

                if (!string.IsNullOrWhiteSpace(handover.Vault.Owner?.Email))
                {
                    emails.Add(_notifications.CreateEmail(
                        handover.Vault.Owner.Email,
                        $"Handover case {handover.CaseNumber} submitted for legal review",
                        ownerMsg));
                }

                await _tx.SaveChangesAsync(token);
                return (Dto: handover.ToSummaryDto(), Emails: emails);
            }, IsolationLevel.Serializable, ct));

            EnqueueEmails(outcome.Emails);
            await NotifyStatusChangedAsync(outcome.Dto, ct);
            return outcome.Dto;
        }
        catch (BusinessRuleException ex) when (ex.Code == LegalVerifierAssignmentService.NoEligibleLegalVerifierCode)
        {
            await _verifierAssignment.RecordAssignmentFailedAsync(caseId, actorId, ct);
            throw;
        }
    }

    public async Task<HandoverCaseSummaryDto> ReleaseCaseAsync(
        int caseId,
        ReleaseHandoverRequest? request = null,
        CancellationToken ct = default)
    {
        var actorId = RequireUserId();
        var preCheck = await _caseAccess.GetForAssignedExecutorAsync(
            caseId, actorId, requireActiveAssignment: true, deniedAuditAction: AuditActions.HandoverReleased, ct: ct);
        HandoverStateMachine.EnsureCanTransition(preCheck.Status, HandoverAction.ReleaseGrants);

        var note = TextUtil.TruncateOrNull(request?.Note?.Trim(), 1000);

        var outcome = await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
        {
            var now = _clock.UtcNow;
            var handover = await _handoverRequests.GetByIdForExecutorAsync(caseId, actorId, token)
                ?? throw new NotFoundException("The requested handover case was not found.");

            HandoverStateMachine.EnsureCanTransition(handover.Status, HandoverAction.ReleaseGrants);

            var coolingOffHours = (await GetHandoverPolicyAsync(token)).CoolingOffHours;
            if (coolingOffHours > 0)
            {
                var approvedVerification = handover.LegalVerifications
                    .Where(v => v.Status == LegalVerificationStatus.Approved && v.ReviewedAt is not null)
                    .OrderByDescending(v => v.Round)
                    .FirstOrDefault();

                if (approvedVerification?.ReviewedAt is DateTime approvedAt)
                {
                    var releaseAvailableAt = approvedAt.AddHours(coolingOffHours);
                    if (now < releaseAvailableAt)
                    {
                        throw new ConflictException(
                            $"Handover case is within the cooling-off period and cannot be released until {releaseAvailableAt:O}.",
                            "COOLING_OFF_ACTIVE");
                    }
                }
            }

            var activeAllocations = await _vaults.GetActiveAllocationsForVaultAsync(handover.VaultId, token);
            if (activeAllocations.Count == 0)
            {
                throw new BusinessRuleException(
                    "Cannot release handover case because the vault has no active beneficiary allocations.",
                    "CANNOT_RELEASE");
            }

            var emails = new List<EmailMessage>();
            await HandoverReleaseHelper.ReleaseGrantsInTransactionAsync(
                _handoverRequests,
                _notifications,
                _audit,
                handover,
                activeAllocations,
                actorId,
                RoleNames.Executor,
                now,
                note ?? "Beneficiary access grants released by executor.",
                emails,
                token);

            await _tx.SaveChangesAsync(token);
            return (Dto: handover.ToSummaryDto(), Emails: emails);
        }, IsolationLevel.Serializable, ct));

        EnqueueEmails(outcome.Emails);
        await NotifyStatusChangedAsync(outcome.Dto, ct);
        return outcome.Dto;
    }

    public async Task<HandoverCaseSummaryDto> CompleteCaseAsync(
        int caseId,
        CompleteHandoverRequest? request = null,
        CancellationToken ct = default)
    {
        var actorId = RequireUserId();
        var preCheck = await _caseAccess.GetForAssignedExecutorAsync(
            caseId, actorId, requireActiveAssignment: true, deniedAuditAction: AuditActions.HandoverCompleted, ct: ct);
        HandoverStateMachine.EnsureCanTransition(preCheck.Status, HandoverAction.CompleteHandover);

        var note = TextUtil.TruncateOrNull(request?.Note?.Trim(), 1000);

        var outcome = await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
        {
            var now = _clock.UtcNow;
            var handover = await _handoverRequests.GetByIdForExecutorAsync(caseId, actorId, token)
                ?? throw new NotFoundException("The requested handover case was not found.");

            var fromStatus = handover.Status;
            var nextStatus = HandoverStateMachine.EnsureCanTransition(fromStatus, HandoverAction.CompleteHandover);

            handover.Status = nextStatus;
            handover.CompletedAt = now;
            handover.Vault.Status = VaultStatus.Closed;

            var openAssignment = await _assignments.GetOpenByVaultAsync(handover.VaultId, token);
            if (openAssignment is not null)
            {
                openAssignment.Status = ExecutorAssignmentStatus.Completed;
                openAssignment.EndedAt = now;
                openAssignment.EndReason = "Handover completed.";
            }

            _handoverRequests.AddStatusHistory(new HandoverStatusHistory
            {
                RequestId = handover.RequestId,
                FromStatus = fromStatus,
                ToStatus = nextStatus,
                Action = nameof(HandoverAction.CompleteHandover),
                ActorUserId = actorId,
                ActorRole = RoleNames.Executor,
                Reason = note ?? "Handover completed by executor.",
                OccurredAt = now,
            });

            _audit.Record(AuditActions.HandoverCompleted, actorId, AuditResults.Success, "HandoverRequest", handover.RequestId);
            _audit.Record(AuditActions.VaultClosed, actorId, AuditResults.Success, "Vault", handover.VaultId);

            var emails = new List<EmailMessage>();
            var message = $"Handover case {handover.CaseNumber} has been completed and the vault is now closed.";
            _notifications.AddInApp(
                actorId,
                "HandoverCompleted",
                "Handover completed",
                message,
                "HandoverRequest",
                handover.RequestId);

            if (!string.IsNullOrWhiteSpace(handover.Executor?.Email))
            {
                emails.Add(_notifications.CreateEmail(
                    handover.Executor.Email,
                    $"Handover case {handover.CaseNumber} completed",
                    message));
            }

            await _tx.SaveChangesAsync(token);
            return (Dto: handover.ToSummaryDto(), Emails: emails);
        }, IsolationLevel.Serializable, ct));

        EnqueueEmails(outcome.Emails);
        await NotifyStatusChangedAsync(outcome.Dto, ct);
        return outcome.Dto;
    }

    public async Task<IReadOnlyList<CaseTimelineEntryDto>> GetTimelineAsync(int caseId, CancellationToken ct = default)
    {
        var actorId = RequireUserId();
        var roles = _currentUser.Roles;
        var handover = await _caseAccess.GetForTimelineAsync(caseId, actorId, roles, ct);

        var isAdmin = roles.Contains(RoleNames.Admin, StringComparer.OrdinalIgnoreCase);
        var maskVerifierIdentity = !isAdmin && handover.Vault.OwnerId == actorId;

        var history = await _handoverRequests.ListStatusHistoryAsync(caseId, ct);
        return history.Select(h => h.ToTimelineDto(maskVerifierIdentity)).ToList();
    }

    public async Task<int> ProcessExpiredCaseAcceptancesAsync(CancellationToken ct = default)
    {
        var now = _clock.UtcNow;
        var expired = await _handoverRequests.GetExpiredPendingExecutorAsync(now, ExpirationBatchSize, ct);
        var processed = 0;

        foreach (var candidate in expired)
        {
            var outcome = await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
            {
                var handover = await _handoverRequests.GetByIdAsync(candidate.RequestId, token);
                if (handover is null
                    || handover.Status != HandoverRequestStatus.Pending_Executor
                    || handover.ExecutorAcceptDeadline is null
                    || handover.ExecutorAcceptDeadline > now)
                {
                    return (Processed: false, CaseId: 0, Status: string.Empty, Version: Guid.Empty, Emails: new List<EmailMessage>());
                }

                var previousExecutorId = handover.ExecutorId;
                var openAssignment = await _assignments.GetOpenByVaultAsync(handover.VaultId, token);
                if (openAssignment is not null && (!previousExecutorId.HasValue || openAssignment.ExecutorId == previousExecutorId.Value))
                {
                    openAssignment.Status = ExecutorAssignmentStatus.Declined;
                    openAssignment.EndedAt = now;
                    openAssignment.EndReason = "Handover case accept SLA expired";
                    await _tx.SaveChangesAsync(token);

                    _audit.Record(
                        AuditActions.ExecutorTimedOut,
                        null,
                        AuditResults.Success,
                        "ExecutorAssignment",
                        openAssignment.ExecutorAssignmentId);
                }

                var emails = new List<EmailMessage>();
                var (replacement, selectionEmails) = await _selection.TryAssignRandomInTransactionAsync(
                    handover.VaultId, "HandoverAcceptSlaExpired", null, token);
                emails.AddRange(selectionEmails);

                var fromStatus = handover.Status;
                handover.DeclineReason = "Executor accept SLA expired.";
                handover.DeclinedAt = now;

                if (replacement is not null)
                {
                    var policy = await GetHandoverPolicyAsync(token);
                    var nextStatus = HandoverStateMachine.EnsureCanTransition(fromStatus, HandoverAction.ExecutorTimeoutReassign);
                    handover.Status = nextStatus;
                    handover.ExecutorId = replacement.ExecutorId;
                    handover.ExecutorAcceptDeadline = replacement.AcceptDeadline ?? now.AddDays(policy.ExecutorAcceptSlaDays);

                    _handoverRequests.AddStatusHistory(new HandoverStatusHistory
                    {
                        RequestId = handover.RequestId,
                        FromStatus = fromStatus,
                        ToStatus = nextStatus,
                        Action = nameof(HandoverAction.ExecutorTimeoutReassign),
                        ActorUserId = null,
                        ActorRole = "System",
                        Reason = "Executor accept SLA expired; reassigned to a new eligible executor.",
                        OccurredAt = now,
                    });

                    _notifications.AddInApp(
                        replacement.ExecutorId,
                        "HandoverOpened",
                        "Handover case awaiting acceptance",
                        $"Handover case {handover.CaseNumber} for vault '{handover.Vault.VaultName}' has been assigned to you. Please respond by {handover.ExecutorAcceptDeadline:yyyy-MM-dd}.",
                        "HandoverRequest",
                        handover.RequestId);

                    var ownerMsg = $"The previous executor did not respond to handover case {handover.CaseNumber} within the acceptance window. A replacement executor has been assigned.";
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
                }
                else
                {
                    handover.ExecutorId = null;
                    handover.ExecutorAcceptDeadline = null;

                    _handoverRequests.AddStatusHistory(new HandoverStatusHistory
                    {
                        RequestId = handover.RequestId,
                        FromStatus = fromStatus,
                        ToStatus = fromStatus,
                        Action = nameof(HandoverAction.ExecutorTimeout),
                        ActorUserId = null,
                        ActorRole = "System",
                        Reason = "Executor accept SLA expired; no eligible replacement executor available.",
                        OccurredAt = now,
                    });

                    var ownerMsg = $"The executor did not respond to handover case {handover.CaseNumber} within the acceptance window, and no eligible replacement executor is currently available.";
                    _notifications.AddInApp(
                        handover.Vault.OwnerId,
                        "HandoverAcceptExpired",
                        "Handover executor acceptance expired",
                        ownerMsg,
                        "HandoverRequest",
                        handover.RequestId);

                    if (!string.IsNullOrWhiteSpace(handover.Vault.Owner?.Email))
                    {
                        emails.Add(_notifications.CreateEmail(
                            handover.Vault.Owner.Email,
                            $"Handover case {handover.CaseNumber} requires attention",
                            ownerMsg));
                    }

                    var adminIds = await _notificationRepo.GetActiveUserIdsByRoleAsync(RoleNames.Admin, token);
                    if (adminIds.Count > 0)
                    {
                        _notifications.AddInAppMany(
                            adminIds,
                            "HandoverReassignmentRequired",
                            "Handover case requires executor reassignment",
                            $"Handover case {handover.CaseNumber} (#{handover.RequestId}) timed out waiting for executor acceptance and no eligible replacement was found.",
                            "HandoverRequest",
                            handover.RequestId);
                    }
                }

                _audit.Record(AuditActions.HandoverDeclined, null, AuditResults.Success, "HandoverRequest", handover.RequestId);
                return (
                    Processed: true,
                    CaseId: handover.RequestId,
                    Status: handover.Status.ToString(),
                    Version: handover.ConcurrencyStamp,
                    Emails: emails);
            }, IsolationLevel.Serializable, ct));

            if (outcome.Processed)
            {
                processed++;
                EnqueueEmails(outcome.Emails);
                await _realtime.NotifyCaseStatusChangedAsync(outcome.CaseId, outcome.Status, outcome.Version, ct);
            }
        }

        return processed;
    }

    private async Task<HandoverDocumentDto> UploadDocumentCoreAsync(
        int caseId,
        UploadHandoverDocumentRequest request,
        HandoverDocumentType documentType,
        bool supersedeExistingDeathCertificate,
        string auditAction,
        CancellationToken ct)
    {
        var actorId = RequireUserId();
        var preCheck = await _caseAccess.GetForAssignedExecutorAsync(
            caseId,
            actorId,
            requireActiveAssignment: true,
            deniedAuditAction: auditAction,
            ct: ct);

        return await UploadValidatedAccessCoreAsync(
            preCheck,
            caseId,
            actorId,
            request,
            documentType,
            supersedeExistingDeathCertificate,
            auditAction,
            ct);
    }

    private async Task<HandoverDocumentDto> UploadValidatedAccessCoreAsync(
        HandoverRequest preCheck,
        int caseId,
        int actorId,
        UploadHandoverDocumentRequest request,
        HandoverDocumentType documentType,
        bool supersedeExistingDeathCertificate,
        string auditAction,
        CancellationToken ct)
    {
        HandoverStateMachine.EnsureCanUploadEvidence(preCheck.Status);

        var validated = await FileValidationRules.ValidateAndReadAsync(
            request.Content,
            request.FileName,
            request.ContentType,
            request.Length,
            FileValidationRules.DefaultMaxFileBytes,
            ct);

        return await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
        {
            var handover = await _handoverRequests.GetByIdForExecutorAsync(caseId, actorId, token)
                ?? throw new NotFoundException("The requested handover case was not found.");

            HandoverStateMachine.EnsureCanUploadEvidence(handover.Status);

            if (supersedeExistingDeathCertificate)
            {
                var existingActive = await _handoverRequests.GetActiveDeathCertificateAsync(caseId, token);
                if (existingActive is not null)
                {
                    existingActive.Status = HandoverDocumentStatus.Superseded;
                    // Must flush Superseded row out of UQ_HANDOVER_DOCUMENTS_RequestId_ActiveDeathCertificate before inserting.
                    await _tx.SaveChangesAsync(token);
                }
            }

            var kekVersion = _policies is not null
                ? (int?)(await _policies.GetEncryptionPolicyAsync(token)).ActiveKekVersion
                : null;
            var storageKey = $"hc/{caseId}/{Guid.NewGuid():N}";
            var encryptedBytes = _encryption.Encrypt(validated.Content, actorId, DocumentEncryptionPurpose, kekVersion);
            _files.Add(storageKey, encryptedBytes);

            var maxRound = await _legalVerifications.GetMaxRoundAsync(caseId, token);
            var doc = new HandoverDocument
            {
                RequestId = caseId,
                DocumentType = documentType,
                Status = HandoverDocumentStatus.Active,
                FileName = TextUtil.Truncate(validated.SafeFileName, 255),
                FileType = validated.ContentType,
                StoragePath = storageKey,
                IsEncrypted = true,
                Sha256 = validated.Sha256Hex,
                SizeBytes = validated.SizeBytes,
                ReviewRound = maxRound + 1,
                UploadedBy = actorId,
            };

            _handoverRequests.AddDocument(doc);
            await _tx.SaveChangesAsync(token);

            _audit.Record(
                auditAction,
                actorId,
                AuditResults.Success,
                "HandoverDocument",
                doc.HandoverDocumentId);

            return doc.ToDto();
        }, IsolationLevel.Serializable, ct));
    }

    private async Task EnsureExecutorStillEligibleAsync(
        int actorId, int vaultId, DateTime now, CancellationToken ct)
    {
        var policy = await GetHandoverPolicyAsync(ct);
        var snapshot = await _assignments.GetCandidateSnapshotAsync(actorId, vaultId, now, ct);
        var adjusted = snapshot is not null && snapshot.HasOpenAssignmentOnVault && snapshot.OpenAssignmentCount > 0
            ? snapshot with { OpenAssignmentCount = snapshot.OpenAssignmentCount - 1 }
            : snapshot;
        ExecutorEligibilityRules.EnsureEligible(adjusted, policy.ExecutorMaxActiveCases, now, EligibilityMode.ExistingHolder);
    }

    private Task<EffectiveHandoverPolicy> GetHandoverPolicyAsync(CancellationToken ct)
        => _policies is not null
            ? _policies.GetHandoverPolicyAsync(ct)
            : Task.FromResult(new EffectiveHandoverPolicy(
                _handoverOptions.ExecutorAcceptSlaDays,
                _handoverOptions.ExecutorMaxActiveCases,
                _handoverOptions.LegalMaxActiveCases,
                _handoverOptions.CoolingOffHours));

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

    private string? DecryptVaultInstructions(byte[]? encrypted, int ownerId, int vaultId)
    {
        if (encrypted is null || encrypted.Length == 0)
        {
            return null;
        }

        try
        {
            var plain = _encryption.Decrypt(encrypted, ownerId, $"vault-instructions:{vaultId}");
            try
            {
                return Encoding.UTF8.GetString(plain);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plain);
            }
        }
        catch (CryptographicException)
        {
            try
            {
                var fallback = _encryption.Decrypt(encrypted, ownerId, VaultInstructionsPurpose);
                try
                {
                    return Encoding.UTF8.GetString(fallback);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(fallback);
                }
            }
            catch (CryptographicException ex)
            {
                throw new DataStoreException(ex);
            }
        }
    }

    private string? DecryptAssetInstructions(DigitalAsset asset, int ownerId)
    {
        var encrypted = asset.HandoverInstructionsEncrypted;
        if (encrypted is null || encrypted.Length == 0)
        {
            return null;
        }

        var encKey = asset.EncryptionKeys
            .OrderByDescending(k => string.Equals(k.Status, "Active", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(k => k.KeyVersion)
            .FirstOrDefault();

        if (encKey is not null)
        {
            byte[]? dek = null;
            try
            {
                dek = _protector.UnwrapDataKey(encKey.EncryptedKey, ownerId, asset.AssetId);
                var plaintext = _protector.DecryptInstructions(dek, asset.AssetId, encKey.KeyVersion, encrypted);
                try
                {
                    return Encoding.UTF8.GetString(plaintext);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(plaintext);
                }
            }
            catch (CryptographicException ex)
            {
                throw new DataStoreException(ex);
            }
            finally
            {
                if (dek is not null)
                {
                    CryptographicOperations.ZeroMemory(dek);
                }
            }
        }

        try
        {
            var plain = _encryption.Decrypt(encrypted, ownerId, AssetInstructionsFallbackPurpose);
            try
            {
                return Encoding.UTF8.GetString(plain);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plain);
            }
        }
        catch (CryptographicException ex)
        {
            throw new DataStoreException(ex);
        }
    }

    private static bool TryParseAdditionalDocumentType(string? raw, out HandoverDocumentType docType)
    {
        docType = default;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        if (int.TryParse(trimmed, out _)
            || !Enum.TryParse<HandoverDocumentType>(trimmed, ignoreCase: true, out var parsed)
            || !Enum.IsDefined(parsed))
        {
            return false;
        }

        if (parsed is not (HandoverDocumentType.SupportingEvidence or HandoverDocumentType.AdditionalInformation))
        {
            return false;
        }

        docType = parsed;
        return true;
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

    private Task NotifyStatusChangedAsync(HandoverCaseSummaryDto dto, CancellationToken ct)
        => _realtime.NotifyCaseStatusChangedAsync(dto.CaseId, dto.Status, dto.Version, ct);
}
