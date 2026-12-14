using System.Data;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.Interfaces;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.FileStore;
using DigitalVault.DAL.Repositories.Interfaces;

namespace DigitalVault.Tests.Unit.Handover;

internal sealed class FakeClock : IClock
{
    public DateTime UtcNow { get; set; } = new(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
}

internal sealed class FakeCurrentUser : ICurrentUser
{
    public bool IsAuthenticated { get; set; } = true;
    public int? UserId { get; set; } = 1;
    public Guid? SessionId { get; set; } = Guid.NewGuid();
    public IReadOnlyCollection<string> Roles { get; set; } = [RoleNames.Owner];
    public string? IpAddress { get; set; } = "127.0.0.1";
    public string? UserAgent { get; set; } = "UnitTest";
}

internal sealed class FakeRandomProvider : IRandomProvider
{
    private readonly Queue<int> _values = new();

    public FakeRandomProvider(params int[] values)
    {
        foreach (var v in values)
        {
            _values.Enqueue(v);
        }
    }

    public int NextInt(int minInclusive, int maxExclusive)
        => _values.Count > 0 ? _values.Dequeue() : minInclusive;
}

internal sealed class FakeTransactionManager : ITransactionManager
{
    private int _depth;

    public bool HasActiveTransaction => _depth > 0;
    public int SaveChangesCallCount { get; private set; }
    public List<IsolationLevel> IsolationLevels { get; } = [];
    public Action? OnSaveChanges { get; set; }

    public Task<int> SaveChangesAsync(CancellationToken ct = default)
    {
        SaveChangesCallCount++;
        OnSaveChanges?.Invoke();
        return Task.FromResult(1);
    }

    public Task ExecuteAsync(
        Func<CancellationToken, Task> operation,
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        CancellationToken ct = default)
        => ExecuteAsync(async token =>
        {
            await operation(token);
            return true;
        }, isolationLevel, ct);

    public async Task<TResult> ExecuteAsync<TResult>(
        Func<CancellationToken, Task<TResult>> operation,
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        CancellationToken ct = default)
    {
        IsolationLevels.Add(isolationLevel);
        _depth++;
        try
        {
            var result = await operation(ct);
            await SaveChangesAsync(ct);
            return result;
        }
        finally
        {
            _depth--;
        }
    }
}

internal sealed class FakeEmailDispatcher : IEmailDispatcher
{
    public List<EmailMessage> Enqueued { get; } = [];

    public void Enqueue(EmailMessage message) => Enqueued.Add(message);
}

internal sealed class FakeAuditService : IAuditService
{
    public sealed record Entry(string Action, int? UserId, string Result, string? EntityType, int? EntityId);

    public List<Entry> Entries { get; } = [];

    public void Record(string action, int? userId, bool success, int? entityId = null, string? entityType = null)
        => Record(action, userId, success ? "Success" : "Failure", entityId is null ? null : entityType ?? "User", entityId);

    public void Record(string action, int? userId, string result, string? entityType, int? entityId)
        => Entries.Add(new Entry(action, userId, result, entityType, entityId));
}

internal sealed class FakeNotificationRepository : INotificationRepository
{
    public List<Notification> Items { get; } = [];
    public List<int> AdminUserIds { get; set; } = [900];

    public Task<(IReadOnlyList<Notification> Items, int TotalCount)> ListForUserAsync(
        int userId, bool? isRead, int page, int pageSize, CancellationToken ct = default)
    {
        var query = Items.Where(n => n.UserId == userId && (!isRead.HasValue || n.IsRead == isRead.Value)).ToList();
        return Task.FromResult<(IReadOnlyList<Notification>, int)>((query, query.Count));
    }

    public Task<int> CountUnreadAsync(int userId, CancellationToken ct = default)
        => Task.FromResult(Items.Count(n => n.UserId == userId && !n.IsRead));

    public Task<Notification?> GetByIdForUserAsync(int notificationId, int userId, CancellationToken ct = default)
        => Task.FromResult(Items.FirstOrDefault(n => n.NotificationId == notificationId && n.UserId == userId));

    public Task<List<Notification>> GetUnreadByUserAsync(int userId, CancellationToken ct = default)
        => Task.FromResult(Items.Where(n => n.UserId == userId && !n.IsRead).ToList());

    public Task<IReadOnlyList<int>> GetActiveUserIdsByRoleAsync(string roleName, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<int>>(roleName == RoleNames.Admin ? AdminUserIds : []);

    public void Add(Notification notification)
    {
        if (notification.NotificationId == 0)
        {
            notification.NotificationId = Items.Count + 1;
        }

        Items.Add(notification);
    }

    public void AddRange(IEnumerable<Notification> notifications)
    {
        foreach (var n in notifications)
        {
            Add(n);
        }
    }
}

internal sealed class FakeVaultRepository : IVaultRepository
{
    public List<Vault> Vaults { get; } = [];
    public List<DigitalAsset> Assets { get; } = [];
    public List<EncryptionKey> Keys { get; } = [];
    public List<BeneficiaryAssignment> Allocations { get; } = [];

    public Task<PagedRows<VaultListItem>> GetPageAsync(
        int ownerId, IReadOnlyCollection<VaultStatus> statuses, int page, int pageSize, CancellationToken ct = default)
    {
        var filtered = Vaults.Where(v => v.OwnerId == ownerId && statuses.Contains(v.Status)).ToList();
        var items = filtered
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(v => new VaultListItem(
                v.VaultId, v.VaultName, v.Description, v.Status, v.CreatedAt, v.UpdatedAt, v.ConcurrencyStamp,
                v.DigitalAssets.Count(a => a.Status == AssetStatus.Active)))
            .ToList();
        return Task.FromResult(new PagedRows<VaultListItem>(items, filtered.Count));
    }

    public Task<VaultListItem?> GetOwnedAsync(int vaultId, int ownerId, CancellationToken ct = default)
    {
        var v = Vaults.FirstOrDefault(x => x.VaultId == vaultId && x.OwnerId == ownerId);
        return Task.FromResult(v is null
            ? null
            : new VaultListItem(
                v.VaultId, v.VaultName, v.Description, v.Status, v.CreatedAt, v.UpdatedAt, v.ConcurrencyStamp,
                v.DigitalAssets.Count(a => a.Status == AssetStatus.Active)));
    }

    public Task<byte[]?> GetHandoverInstructionsAsync(int vaultId, int ownerId, CancellationToken ct = default)
        => Task.FromResult(Vaults.FirstOrDefault(v => v.VaultId == vaultId && v.OwnerId == ownerId)?.HandoverInstructionsEncrypted);

    public Task<Vault?> GetOwnedForUpdateAsync(int vaultId, int ownerId, CancellationToken ct = default)
        => Task.FromResult(Vaults.FirstOrDefault(v => v.VaultId == vaultId && v.OwnerId == ownerId));

    public Task<Vault?> GetOwnedWithOwnerAsync(int vaultId, int ownerId, CancellationToken ct = default)
        => Task.FromResult(Vaults.FirstOrDefault(v => v.VaultId == vaultId && v.OwnerId == ownerId));

    public Task<Vault?> GetByIdWithOwnerAsync(int vaultId, CancellationToken ct = default)
        => Task.FromResult(Vaults.FirstOrDefault(v => v.VaultId == vaultId));

    public Task<Vault?> GetOwnedByNameAsync(int ownerId, string vaultName, CancellationToken ct = default)
        => Task.FromResult(Vaults.FirstOrDefault(v => v.OwnerId == ownerId && v.VaultName == vaultName));

    public Task<List<Vault>> GetActiveVaultsByOwnerAsync(int ownerId, CancellationToken ct = default)
        => Task.FromResult(Vaults.Where(v => v.OwnerId == ownerId && v.Status == VaultStatus.Active).OrderBy(v => v.VaultId).ToList());

    public Task<List<BeneficiaryAssignment>> GetActiveAllocationsForVaultAsync(int vaultId, CancellationToken ct = default)
    {
        var fromVault = Vaults
            .Where(v => v.VaultId == vaultId)
            .SelectMany(v => v.DigitalAssets)
            .Where(a => a.Status == AssetStatus.Active)
            .SelectMany(a => a.BeneficiaryAssignments)
            .Where(ba => ba.Status == BeneficiaryAssignmentStatus.Active);

        var fromLists = Allocations
            .Where(ba => ba.Status == BeneficiaryAssignmentStatus.Active
                && ((ba.Asset is not null && ba.Asset.VaultId == vaultId && ba.Asset.Status == AssetStatus.Active)
                    || Assets.Any(a => a.AssetId == ba.AssetId && a.VaultId == vaultId && a.Status == AssetStatus.Active)));

        var combined = fromVault
            .Concat(fromLists)
            .DistinctBy(ba => ba.AssignmentId)
            .OrderBy(ba => ba.AssignmentId)
            .ToList();

        return Task.FromResult(combined);
    }

    public Task<bool> HasOpenHandoverAsync(int vaultId, CancellationToken ct = default)
        => Task.FromResult(false);

    public Task<bool> IsOpenExecutorAsync(int vaultId, int userId, CancellationToken ct = default)
        => Task.FromResult(false);

    public void Add(Vault vault) => Vaults.Add(vault);
    public void AddAsset(DigitalAsset asset) => Assets.Add(asset);
    public void AddEncryptionKey(EncryptionKey key) => Keys.Add(key);
    public void AddBeneficiaryAssignment(BeneficiaryAssignment assignment) => Allocations.Add(assignment);
    public void Touch(Vault vault) { }
}

internal sealed class FakeExecutorAssignmentRepository : IExecutorAssignmentRepository
{
    public List<ExecutorAssignment> Assignments { get; } = [];
    public List<ExecutorCandidateSnapshot> Candidates { get; } = [];
    public int NextId { get; set; } = 1;
    public bool EnforceSingleOpenSlotOnAdd { get; set; } = true;
    public int SaveChangesAtLastAdd { get; private set; }
    private readonly Func<int>? _getSaveCount;

    public FakeExecutorAssignmentRepository(Func<int>? getSaveCount = null)
    {
        _getSaveCount = getSaveCount;
    }

    public Task<ExecutorAssignment?> GetOpenByVaultAsync(int vaultId, CancellationToken ct = default)
        => Task.FromResult(Assignments.FirstOrDefault(a =>
            a.VaultId == vaultId && StatusSets.OpenExecutorAssignment.Contains(a.Status)));

    public Task<ExecutorAssignment?> GetActiveByVaultAsync(int vaultId, CancellationToken ct = default)
        => Task.FromResult(Assignments.FirstOrDefault(a =>
            a.VaultId == vaultId && a.Status == ExecutorAssignmentStatus.Active));

    public Task<ExecutorAssignment?> GetByIdForExecutorAsync(int assignmentId, int executorUserId, CancellationToken ct = default)
        => Task.FromResult(Assignments.FirstOrDefault(a =>
            a.ExecutorAssignmentId == assignmentId && a.ExecutorId == executorUserId));

    public Task<ExecutorAssignment?> GetOpenByIdForExecutorAsync(int assignmentId, int executorUserId, CancellationToken ct = default)
        => Task.FromResult(Assignments.FirstOrDefault(a =>
            a.ExecutorAssignmentId == assignmentId
            && a.ExecutorId == executorUserId
            && StatusSets.OpenExecutorAssignment.Contains(a.Status)));

    public Task<(IReadOnlyList<ExecutorAssignment> Items, int TotalCount)> ListByExecutorAsync(
        int executorUserId, ExecutorAssignmentStatus? status, int page, int pageSize, CancellationToken ct = default)
    {
        var query = Assignments.Where(a => a.ExecutorId == executorUserId && (!status.HasValue || a.Status == status.Value)).ToList();
        var items = query.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        return Task.FromResult<(IReadOnlyList<ExecutorAssignment>, int)>((items, query.Count));
    }

    public Task<IReadOnlyList<ExecutorAssignment>> ListByVaultAsync(int vaultId, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<ExecutorAssignment>>(
            Assignments.Where(a => a.VaultId == vaultId)
                .OrderByDescending(a => a.AssignedAt)
                .ThenByDescending(a => a.ExecutorAssignmentId)
                .ToList());

    public Task<IReadOnlyList<ExecutorCandidateSnapshot>> GetEligibleCandidatesAsync(
        int vaultId, int maxActiveCases, DateTime now, CancellationToken ct = default)
    {
        var eligible = Candidates
            .Where(c => c.HasExecutorRole
                && c.Status == UserStatus.Active
                && (c.LockedUntil is null || c.LockedUntil <= now)
                && !c.IsVaultOwner
                && !c.IsVaultBeneficiary
                && !c.HasEndedAssignmentOnVault
                && !c.HasOpenAssignmentOnVault
                && c.OpenAssignmentCount < maxActiveCases)
            .OrderBy(c => c.UserId)
            .ToList();
        return Task.FromResult<IReadOnlyList<ExecutorCandidateSnapshot>>(eligible);
    }

    public Task<PagedRows<EligibleExecutorRow>> GetEligibleExecutorsPageAsync(
        int ownerId, int? vaultId, int maxActiveCases, DateTime now, string? search, int page, int pageSize, CancellationToken ct = default)
    {
        var query = Candidates
            .Where(c => c.HasExecutorRole
                && c.UserId != ownerId
                && c.Status == UserStatus.Active
                && (c.LockedUntil is null || c.LockedUntil <= now)
                && c.OpenAssignmentCount < maxActiveCases);

        if (vaultId.HasValue)
        {
            query = query.Where(c => !c.IsVaultOwner && !c.IsVaultBeneficiary && !c.HasEndedAssignmentOnVault && !c.HasOpenAssignmentOnVault);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(c => c.FullName.Contains(term, StringComparison.OrdinalIgnoreCase));
        }

        var ordered = query
            .OrderBy(c => c.FullName, StringComparer.Ordinal)
            .ThenBy(c => c.UserId)
            .ToList();

        var items = ordered
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(c => new EligibleExecutorRow(c.UserId, c.FullName))
            .ToList();

        return Task.FromResult(new PagedRows<EligibleExecutorRow>(items, ordered.Count));
    }

    public Task<ExecutorCandidateSnapshot?> GetCandidateSnapshotAsync(
        int userId, int vaultId, DateTime now, CancellationToken ct = default)
        => Task.FromResult(Candidates.FirstOrDefault(c => c.UserId == userId));

    public Task<List<ExecutorAssignment>> GetExpiredPendingAsync(DateTime now, int batchSize, CancellationToken ct = default)
        => Task.FromResult(Assignments
            .Where(a => a.Status == ExecutorAssignmentStatus.Pending && a.AcceptDeadline is not null && a.AcceptDeadline <= now)
            .OrderBy(a => a.AcceptDeadline)
            .Take(batchSize)
            .ToList());

    public void Add(ExecutorAssignment assignment)
    {
        if (EnforceSingleOpenSlotOnAdd
            && StatusSets.OpenExecutorAssignment.Contains(assignment.Status)
            && Assignments.Any(a => a.VaultId == assignment.VaultId && StatusSets.OpenExecutorAssignment.Contains(a.Status)))
        {
            throw new InvalidOperationException("Filtered unique index UQ_EXECUTOR_ASSIGNMENTS_VaultId_Open violation.");
        }

        if (assignment.ExecutorAssignmentId == 0)
        {
            assignment.ExecutorAssignmentId = NextId++;
        }

        SaveChangesAtLastAdd = _getSaveCount?.Invoke() ?? 0;
        Assignments.Add(assignment);
    }

    public void SetExpectedConcurrencyStamp(ExecutorAssignment assignment, Guid expectedStamp) { }
}

internal sealed class FakeHandoverRequestRepository : IHandoverRequestRepository
{
    public List<HandoverRequest> Requests { get; } = [];
    public List<HandoverDocument> Documents { get; } = [];
    public List<HandoverStatusHistory> Histories { get; } = [];
    public List<HandoverCase> Cases { get; } = [];
    public List<BeneficiaryReceipt> Receipts { get; } = [];
    private int _nextRequestId = 1;
    private int _nextDocumentId = 1;
    private int _nextCaseId = 1;
    private int _nextReceiptId = 1;
    private int _nextHistoryId = 1;
    public bool EnforceActiveDeathCertUniqueOnAdd { get; set; } = true;
    public int SaveChangesAtLastDocAdd { get; private set; }
    private readonly Func<int>? _getSaveCount;

    public FakeHandoverRequestRepository(Func<int>? getSaveCount = null)
    {
        _getSaveCount = getSaveCount;
    }

    public Task<HandoverRequest?> GetByIdAsync(int requestId, CancellationToken ct = default)
        => Task.FromResult(Requests.FirstOrDefault(r => r.RequestId == requestId));

    public Task<HandoverRequest?> GetByIdForOwnerAsync(int requestId, int ownerId, CancellationToken ct = default)
        => Task.FromResult(Requests.FirstOrDefault(r => r.RequestId == requestId && r.Vault.OwnerId == ownerId));

    public Task<HandoverRequest?> GetByIdForExecutorAsync(int requestId, int executorUserId, CancellationToken ct = default)
        => Task.FromResult(Requests.FirstOrDefault(r => r.RequestId == requestId && r.ExecutorId == executorUserId));

    public Task<HandoverRequest?> GetDetailForExecutorAsync(int requestId, int executorUserId, CancellationToken ct = default)
        => Task.FromResult(Requests.FirstOrDefault(r => r.RequestId == requestId && r.ExecutorId == executorUserId));

    public Task<HandoverRequest?> GetByIdForLegalDecisionAsync(int requestId, CancellationToken ct = default)
        => Task.FromResult(Requests.FirstOrDefault(r => r.RequestId == requestId));

    public Task<HandoverRequest?> GetDetailForLegalVerifierAsync(int requestId, int verifierUserId, CancellationToken ct = default)
        => Task.FromResult(Requests.FirstOrDefault(r =>
            r.RequestId == requestId && r.LegalVerifications.Any(v => v.VerifierId == verifierUserId)));

    public Task<HandoverRequest?> GetForLegalAccessAsync(int requestId, int verifierUserId, CancellationToken ct = default)
        => Task.FromResult(Requests.FirstOrDefault(r =>
            r.RequestId == requestId && r.LegalVerifications.Any(v => v.VerifierId == verifierUserId)));

    public Task<HandoverRequest?> GetByIdForTimelineAsync(int requestId, CancellationToken ct = default)
        => Task.FromResult(Requests.FirstOrDefault(r => r.RequestId == requestId));

    public Task<HandoverRequest?> GetByIdForConversationAsync(int requestId, CancellationToken ct = default)
        => Task.FromResult(Requests.FirstOrDefault(r => r.RequestId == requestId));

    public Task<HandoverRequest?> GetOpenByVaultAsync(int vaultId, CancellationToken ct = default)
        => Task.FromResult(Requests.FirstOrDefault(r => r.VaultId == vaultId && StatusSets.OpenHandoverRequest.Contains(r.Status)));

    public Task<bool> HasOpenForVaultAsync(int vaultId, CancellationToken ct = default)
        => Task.FromResult(Requests.Any(r => r.VaultId == vaultId && StatusSets.OpenHandoverRequest.Contains(r.Status)));

    public Task<bool> CaseNumberExistsAsync(string caseNumber, CancellationToken ct = default)
        => Task.FromResult(Requests.Any(r => r.CaseNumber == caseNumber));

    public Task<HandoverCase?> GetCaseForBeneficiaryAsync(int handoverId, int beneficiaryId, CancellationToken ct = default)
        => Task.FromResult(Cases.FirstOrDefault(c => c.HandoverId == handoverId && c.Assignment.BeneficiaryId == beneficiaryId));

    public Task<bool> HasUnreceivedCasesAsync(int requestId, int excludeHandoverId, CancellationToken ct = default)
        => Task.FromResult(Cases.Any(c =>
            c.RequestId == requestId && c.HandoverId != excludeHandoverId && c.Status != HandoverCaseStatus.Received));

    public Task<HandoverDocument?> GetActiveDeathCertificateAsync(int requestId, CancellationToken ct = default)
        => Task.FromResult(Documents.FirstOrDefault(d =>
            d.RequestId == requestId && d.DocumentType == HandoverDocumentType.DeathCertificate && d.Status == HandoverDocumentStatus.Active));

    public Task<bool> HasActiveEvidenceAsync(int requestId, CancellationToken ct = default)
        => Task.FromResult(Documents.Any(d =>
            d.RequestId == requestId
            && d.Status == HandoverDocumentStatus.Active
            && d.DocumentType is HandoverDocumentType.DeathCertificate
                or HandoverDocumentType.SupportingEvidence
                or HandoverDocumentType.AdditionalInformation));

    public Task<IReadOnlyList<HandoverDocument>> ListDocumentsAsync(int requestId, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<HandoverDocument>>(Documents.Where(d => d.RequestId == requestId).ToList());

    public Task<HandoverDocument?> GetDocumentForRequestAsync(int requestId, int documentId, CancellationToken ct = default)
        => Task.FromResult(Documents.FirstOrDefault(d => d.RequestId == requestId && d.HandoverDocumentId == documentId));

    public Task<List<HandoverRequest>> GetExpiredPendingExecutorAsync(DateTime now, int batchSize, CancellationToken ct = default)
        => Task.FromResult(Requests.Where(r => r.Status == HandoverRequestStatus.Pending_Executor && r.ExecutorAcceptDeadline <= now).Take(batchSize).ToList());

    public Task<List<HandoverRequest>> GetApprovedReadyForReleaseAsync(DateTime releaseBeforeUtc, int batchSize, CancellationToken ct = default)
        => Task.FromResult(Requests
            .Where(r => r.Status == HandoverRequestStatus.Approved
                && r.CompletedAt == null
                && r.LegalVerifications.Any(v =>
                    v.Status == LegalVerificationStatus.Approved
                    && v.ReviewedAt != null
                    && v.ReviewedAt <= releaseBeforeUtc))
            .OrderBy(r => r.RequestId)
            .Take(batchSize)
            .ToList());

    public Task<(IReadOnlyList<HandoverRequest> Items, int TotalCount)> ListByExecutorAsync(
        int executorUserId, HandoverRequestStatus? status, int page, int pageSize, CancellationToken ct = default)
    {
        var items = Requests.Where(r => r.ExecutorId == executorUserId && (!status.HasValue || r.Status == status.Value)).ToList();
        return Task.FromResult<(IReadOnlyList<HandoverRequest>, int)>((items, items.Count));
    }

    public Task<(IReadOnlyList<HandoverRequest> Items, int TotalCount)> ListByVerifierAsync(
        int verifierUserId, HandoverRequestStatus? status, int page, int pageSize, CancellationToken ct = default)
    {
        var filtered = Requests
            .Where(r => r.LegalVerifications.Any(v => v.VerifierId == verifierUserId)
                && (!status.HasValue || r.Status == status.Value))
            .OrderByDescending(r => r.SubmittedAt ?? r.InitiatedAt)
            .ThenByDescending(r => r.RequestId)
            .ToList();
        var items = filtered.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        return Task.FromResult<(IReadOnlyList<HandoverRequest>, int)>((items, filtered.Count));
    }

    public Task<(IReadOnlyList<HandoverRequest> Items, int TotalCount)> ListAllAsync(
        HandoverRequestStatus? status, int page, int pageSize, CancellationToken ct = default)
    {
        var items = Requests.Where(r => !status.HasValue || r.Status == status.Value).ToList();
        return Task.FromResult<(IReadOnlyList<HandoverRequest>, int)>((items, items.Count));
    }

    public Task<IReadOnlySet<int>> GetExistingCaseAssignmentIdsAsync(int requestId, CancellationToken ct = default)
        => Task.FromResult<IReadOnlySet<int>>(
            Cases.Where(c => c.RequestId == requestId).Select(c => c.AssignmentId).ToHashSet());

    public Task<IReadOnlyList<HandoverStatusHistory>> ListStatusHistoryAsync(int requestId, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<HandoverStatusHistory>>(Histories.Where(h => h.RequestId == requestId).ToList());

    public void Add(HandoverRequest request)
    {
        if (request.RequestId == 0)
        {
            request.RequestId = _nextRequestId++;
        }

        Requests.Add(request);
    }

    public void AddDocument(HandoverDocument document)
    {
        if (EnforceActiveDeathCertUniqueOnAdd
            && document.DocumentType == HandoverDocumentType.DeathCertificate
            && document.Status == HandoverDocumentStatus.Active
            && Documents.Any(d => d.RequestId == document.RequestId
                && d.DocumentType == HandoverDocumentType.DeathCertificate
                && d.Status == HandoverDocumentStatus.Active))
        {
            throw new InvalidOperationException("Filtered unique index UQ_HANDOVER_DOCUMENTS_RequestId_ActiveDeathCertificate violation.");
        }

        if (document.HandoverDocumentId == 0)
        {
            document.HandoverDocumentId = _nextDocumentId++;
        }

        SaveChangesAtLastDocAdd = _getSaveCount?.Invoke() ?? 0;
        Documents.Add(document);
    }

    public void AddStatusHistory(HandoverStatusHistory history)
    {
        if (history.HistoryId == 0)
        {
            history.HistoryId = _nextHistoryId++;
        }

        Histories.Add(history);
    }
    public void AddCase(HandoverCase handoverCase)
    {
        if (handoverCase.HandoverId == 0)
        {
            handoverCase.HandoverId = _nextCaseId++;
        }

        Cases.Add(handoverCase);
    }

    public void AddReceipt(BeneficiaryReceipt receipt)
    {
        if (receipt.ReceiptId == 0)
        {
            receipt.ReceiptId = _nextReceiptId++;
        }

        Receipts.Add(receipt);
    }

    public void SetExpectedConcurrencyStamp(HandoverRequest request, Guid expectedStamp) { }
}

internal sealed class FakeProofOfLifeRepository : IProofOfLifeRepository
{
    public List<ProofOfLife> Items { get; } = [];
    private int _nextId = 1;

    public Task<ProofOfLife?> GetAsync(int userId, CancellationToken ct = default)
        => Task.FromResult(Items.FirstOrDefault(p => p.UserId == userId));

    public Task<ProofOfLife?> GetForUpdateAsync(int userId, CancellationToken ct = default)
        => Task.FromResult(Items.FirstOrDefault(p => p.UserId == userId));

    public Task<ProofOfLife?> GetByUserIdAsync(int userId, CancellationToken ct = default)
        => Task.FromResult(Items.FirstOrDefault(p => p.UserId == userId));

    public Task<ProofOfLife?> GetByUserIdReadOnlyAsync(int userId, CancellationToken ct = default)
        => Task.FromResult(Items.FirstOrDefault(p => p.UserId == userId));

    public Task<List<ProofOfLife>> GetDueForReminderAsync(
        DateTime reminderCutoffUtc, DateTime cooldownCutoffUtc, int batchSize, CancellationToken ct = default)
        => Task.FromResult(Items
            .Where(p => p.Status == ProofOfLifeStatus.Active
                && p.NextPingDue <= reminderCutoffUtc
                && (p.LastReminderSentAt is null || p.LastReminderSentAt <= cooldownCutoffUtc))
            .Take(batchSize)
            .ToList());

    public Task<List<ProofOfLife>> GetDueForWarningAsync(DateTime now, int batchSize, CancellationToken ct = default)
        => Task.FromResult(Items
            .Where(p => p.Status == ProofOfLifeStatus.Active && p.NextPingDue <= now)
            .Take(batchSize)
            .ToList());

    public Task<List<ProofOfLife>> GetOverdueForTriggerAsync(DateTime now, int batchSize, CancellationToken ct = default)
        => Task.FromResult(Items
            .Where(p => (p.Status == ProofOfLifeStatus.Active || p.Status == ProofOfLifeStatus.Warning)
                && p.NextPingDue.AddDays(p.GracePeriodDays) <= now)
            .Take(batchSize)
            .ToList());

    /// <summary>Owner ids the fake reports as "Active vault but no row" (rows that exist are skipped).</summary>
    public List<int> OwnersWithActiveVault { get; } = [];

    public Task<List<int>> GetOwnerIdsWithActiveVaultAndNoRowAsync(int batchSize, CancellationToken ct = default)
        => Task.FromResult(OwnersWithActiveVault.Where(id => Items.All(p => p.UserId != id)).Take(batchSize).ToList());

    public void Add(ProofOfLife proofOfLife)
    {
        if (proofOfLife.CheckId == 0)
        {
            proofOfLife.CheckId = _nextId++;
        }

        Items.Add(proofOfLife);
    }
}

internal sealed class FakeLegalVerificationRepository : ILegalVerificationRepository
{
    public List<LegalVerification> Verifications { get; } = [];
    public List<VerifierCandidateSnapshot> Candidates { get; } = [];
    public List<SigningKey> SigningKeys { get; } = [];
    public List<DigitalSignature> Signatures { get; } = [];
    private int _nextId = 1;
    private int _nextSigningKeyId = 1;
    private int _nextSignatureId = 1;

    public Task<LegalVerification?> GetByIdForVerifierAsync(int verificationId, int verifierUserId, CancellationToken ct = default)
        => Task.FromResult(Verifications.FirstOrDefault(v => v.VerificationId == verificationId && v.VerifierId == verifierUserId));

    public Task<LegalVerification?> GetPendingByRequestForVerifierAsync(int requestId, int verifierUserId, CancellationToken ct = default)
        => Task.FromResult(Verifications.FirstOrDefault(v => v.RequestId == requestId && v.VerifierId == verifierUserId && v.Status == LegalVerificationStatus.Pending));

    public Task<LegalVerification?> GetPendingByRequestAsync(int requestId, CancellationToken ct = default)
        => Task.FromResult(Verifications.FirstOrDefault(v => v.RequestId == requestId && v.Status == LegalVerificationStatus.Pending));

    public Task<LegalVerification?> GetLatestByRequestAsync(int requestId, CancellationToken ct = default)
        => Task.FromResult(Verifications.Where(v => v.RequestId == requestId).OrderByDescending(v => v.Round).FirstOrDefault());

    public Task<int> GetMaxRoundAsync(int requestId, CancellationToken ct = default)
        => Task.FromResult(Verifications.Where(v => v.RequestId == requestId).Select(v => (int?)v.Round).Max() ?? 0);

    public Task<(IReadOnlyList<LegalVerification> Items, int TotalCount)> ListByVerifierAsync(
        int verifierUserId, LegalVerificationStatus? status, int page, int pageSize, CancellationToken ct = default)
        => Task.FromResult<(IReadOnlyList<LegalVerification>, int)>(([], 0));

    public Task<(IReadOnlyList<LegalVerification> Items, int TotalCount)> ListHistoryByVerifierAsync(
        int verifierUserId, LegalVerificationStatus? decision, int page, int pageSize, CancellationToken ct = default)
    {
        var filtered = Verifications
            .Where(v => v.VerifierId == verifierUserId
                && v.Status != LegalVerificationStatus.Pending
                && (!decision.HasValue || v.Status == decision.Value))
            .OrderByDescending(v => v.ReviewedAt ?? v.SubmittedAt)
            .ThenByDescending(v => v.VerificationId)
            .ToList();
        var items = filtered.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        return Task.FromResult<(IReadOnlyList<LegalVerification>, int)>((items, filtered.Count));
    }

    public Task<IReadOnlyList<VerifierCandidateSnapshot>> GetEligibleCandidatesAsync(
        int vaultId, int maxActiveCases, DateTime now, CancellationToken ct = default)
    {
        var eligible = Candidates
            .Where(c => c.HasLegalVerifierRole
                && c.Status == UserStatus.Active
                && (c.LockedUntil is null || c.LockedUntil <= now)
                && !c.IsVaultParticipant
                && c.PendingVerificationCount < maxActiveCases)
            .OrderBy(c => c.UserId)
            .ToList();
        return Task.FromResult<IReadOnlyList<VerifierCandidateSnapshot>>(eligible);
    }

    public Task<VerifierCandidateSnapshot?> GetCandidateSnapshotAsync(
        int userId, int vaultId, DateTime now, CancellationToken ct = default)
        => Task.FromResult(Candidates.FirstOrDefault(c => c.UserId == userId));

    public Task<SigningKey?> GetActiveSigningKeyAsync(int verifierUserId, CancellationToken ct = default)
        => Task.FromResult(SigningKeys.FirstOrDefault(k => k.UserId == verifierUserId && k.Status == SigningKeyStatus.Active));

    public Task<int> GetMaxSigningKeyVersionAsync(int verifierUserId, CancellationToken ct = default)
        => Task.FromResult(SigningKeys.Where(k => k.UserId == verifierUserId).Select(k => (int?)k.KeyVersion).Max() ?? 0);

    public void Add(LegalVerification verification)
    {
        if (verification.VerificationId == 0)
        {
            verification.VerificationId = _nextId++;
        }

        Verifications.Add(verification);
    }

    public void AddSignature(DigitalSignature signature)
    {
        if (signature.SignatureId == 0)
        {
            signature.SignatureId = _nextSignatureId++;
        }

        Signatures.Add(signature);
        var verification = Verifications.FirstOrDefault(v => v.VerificationId == signature.VerificationId);
        if (verification is not null && !verification.DigitalSignatures.Contains(signature))
        {
            verification.DigitalSignatures.Add(signature);
            signature.Verification ??= verification;
        }
    }

    public void AddSigningKey(SigningKey signingKey)
    {
        if (signingKey.SigningKeyId == 0)
        {
            signingKey.SigningKeyId = _nextSigningKeyId++;
        }

        SigningKeys.Add(signingKey);
    }

    public void SetExpectedConcurrencyStamp(LegalVerification verification, Guid expectedStamp) { }
}

internal sealed class FakeUserRepository : IUserRepository
{
    public List<User> Users { get; } = [];

    public Task<bool> EmailExistsAsync(string normalizedEmail, CancellationToken ct = default)
        => Task.FromResult(Users.Any(u => u.Email == normalizedEmail));

    public Task<User?> GetByEmailAsync(string normalizedEmail, CancellationToken ct = default)
        => Task.FromResult(Users.FirstOrDefault(u => u.Email == normalizedEmail));

    public Task<User?> GetByEmailForLoginAsync(string normalizedEmail, CancellationToken ct = default)
        => Task.FromResult(Users.FirstOrDefault(u => u.Email == normalizedEmail));

    public Task<User?> GetByEmailWithRolesAsync(string normalizedEmail, CancellationToken ct = default)
        => Task.FromResult(Users.FirstOrDefault(u => u.Email == normalizedEmail));

    public Task<User?> GetByIdWithRolesAsync(int userId, CancellationToken ct = default)
        => Task.FromResult(Users.FirstOrDefault(u => u.UserId == userId));

    public Task<UserCredentials?> GetCredentialsByEmailAsync(string normalizedEmail, CancellationToken ct = default)
        => Task.FromResult<UserCredentials?>(null);

    public Task<UserAuthSnapshot?> GetAuthSnapshotAsync(int userId, Guid sessionId, DateTime now, CancellationToken ct = default)
        => Task.FromResult<UserAuthSnapshot?>(null);

    public Task<bool> HasEnabledTwoFactorAsync(int userId, CancellationToken ct = default)
        => Task.FromResult(false);

    public Task<UserCredentials?> GetCredentialsByIdAsync(int userId, CancellationToken ct = default)
        => Task.FromResult<UserCredentials?>(null);

    public Task<User?> GetByIdForUpdateAsync(int userId, CancellationToken ct = default)
        => Task.FromResult(Users.FirstOrDefault(u => u.UserId == userId));

    public void RemoveAuthentication(Authentication authentication) { }
    public Task<Role?> GetRoleByNameAsync(string roleName, CancellationToken ct = default) => Task.FromResult<Role?>(null);
    public void Add(User user) => Users.Add(user);
}

internal sealed class FakeOtpChallengeRepository : IOtpChallengeRepository
{
    public List<OtpChallenge> Challenges { get; } = [];
    private readonly Func<DateTime>? _getNow;

    public FakeOtpChallengeRepository(Func<DateTime>? getNow = null)
    {
        _getNow = getNow;
    }

    public void Add(OtpChallenge challenge)
    {
        if (challenge.CreatedAt == default)
        {
            challenge.CreatedAt = _getNow?.Invoke() ?? DateTime.UtcNow;
        }

        Challenges.Add(challenge);
    }

    public Task<OtpChallenge?> GetLatestAsync(int userId, OtpPurpose purpose, CancellationToken ct = default)
        => Task.FromResult(Challenges
            .Where(c => c.UserId == userId && c.Purpose == purpose)
            .OrderByDescending(c => c.CreatedAt)
            .FirstOrDefault());

    public Task<OtpChallenge?> GetLatestUnconsumedAsync(int userId, OtpPurpose purpose, CancellationToken ct = default)
        => Task.FromResult(Challenges
            .Where(c => c.UserId == userId && c.Purpose == purpose && c.ConsumedAt == null)
            .OrderByDescending(c => c.CreatedAt)
            .FirstOrDefault());

    public Task<List<OtpChallenge>> GetUnconsumedAsync(int userId, OtpPurpose purpose, CancellationToken ct = default)
        => Task.FromResult(Challenges
            .Where(c => c.UserId == userId && c.Purpose == purpose && c.ConsumedAt == null)
            .ToList());

    public Task<List<OtpChallenge>> GetAllUnconsumedForUserAsync(int userId, CancellationToken ct = default)
        => Task.FromResult(Challenges.Where(c => c.UserId == userId && c.ConsumedAt == null).ToList());
}

internal sealed class FakeConversationRepository : IConversationRepository
{
    public List<Conversation> Conversations { get; } = [];
    public List<Message> Messages { get; } = [];
    private int _nextConversationId = 1;
    private long _nextMessageId = 1;
    private readonly Func<IReadOnlyList<HandoverDocument>>? _getDocuments;

    public FakeConversationRepository(Func<IReadOnlyList<HandoverDocument>>? getDocuments = null)
    {
        _getDocuments = getDocuments;
    }

    public Task<Conversation?> GetByRequestIdAsync(int requestId, CancellationToken ct = default)
        => Task.FromResult(Conversations.FirstOrDefault(c => c.RequestId == requestId));

    public Task<(IReadOnlyList<Message> Items, int TotalCount)> GetMessagesPagedAsync(
        int conversationId, int page, int pageSize, CancellationToken ct = default)
    {
        var docs = _getDocuments?.Invoke();
        var filtered = Messages
            .Where(m => m.ConversationId == conversationId)
            .OrderByDescending(m => m.SentAt)
            .ThenByDescending(m => m.MessageId)
            .ToList();

        if (docs is not null)
        {
            foreach (var m in filtered)
            {
                if (m.HandoverDocumentId.HasValue && m.HandoverDocument is null)
                {
                    m.HandoverDocument = docs.FirstOrDefault(d => d.HandoverDocumentId == m.HandoverDocumentId.Value);
                }
            }
        }

        var items = filtered.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        return Task.FromResult<(IReadOnlyList<Message>, int)>((items, filtered.Count));
    }

    public Task<List<Message>> GetUnreadFromOtherSenderAsync(
        int conversationId, int readerUserId, CancellationToken ct = default)
        => Task.FromResult(Messages
            .Where(m => m.ConversationId == conversationId && m.SenderId != readerUserId && !m.IsRead)
            .ToList());

    public void AddConversation(Conversation conversation)
    {
        if (conversation.RequestId.HasValue
            && Conversations.Any(c => c.RequestId == conversation.RequestId))
        {
            throw new InvalidOperationException("Unique index UQ_CONVERSATIONS_RequestId violation.");
        }

        if (conversation.ConversationId == 0)
        {
            conversation.ConversationId = _nextConversationId++;
        }

        Conversations.Add(conversation);
    }

    public void AddMessage(Message message)
    {
        if (message.MessageId == 0)
        {
            message.MessageId = _nextMessageId++;
        }

        Messages.Add(message);
    }
}

internal sealed class InMemoryFileStorage : IFileStorage
{
    public Dictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);

    public void Add(string storageKey, byte[] content) => Files[storageKey] = content;

    public Task<byte[]?> GetAsync(string storageKey, CancellationToken ct = default)
        => Task.FromResult(Files.TryGetValue(storageKey, out var bytes) ? bytes : null);
}

internal static class HandoverTestOptions
{
    public static HandoverOptions DefaultHandover { get; } = new()
    {
        ExecutorAcceptSlaDays = 7,
        ExecutorMaxActiveCases = 10,
        LegalMaxActiveCases = 10,
        CoolingOffHours = 0,
        JobPollingIntervalMinutes = 60,
    };

    public static ProofOfLifeOptions DefaultPol { get; } = new()
    {
        DefaultFrequencyDays = 90,
        DefaultGracePeriodDays = 30,
        ReminderBeforeDays = 7,
        ReminderCooldownHours = 24,
    };

    public static OtpOptions DefaultOtp { get; } = new()
    {
        HashKey = "test-otp-hash-key-at-least-32-bytes-long-1234",
        ExpiryMinutes = 10,
        MaxAttempts = 5,
        ResendCooldownSeconds = 60,
    };
}

internal sealed class FakeInvitationRepository : IInvitationRepository
{
    public List<Invitation> Items { get; } = [];
    private int _nextId = 1;

    public Task<Invitation?> GetLatestForVaultAsync(int vaultId, InvitationType type, CancellationToken ct = default)
        => Task.FromResult(Items.Where(i => i.VaultId == vaultId && i.InvitationType == type)
            .OrderByDescending(i => i.CreatedAt).ThenByDescending(i => i.InvitationId).FirstOrDefault());

    public Task<Invitation?> GetPendingForUpdateAsync(int vaultId, InvitationType type, CancellationToken ct = default)
        => Task.FromResult(Items.FirstOrDefault(i => i.VaultId == vaultId && i.InvitationType == type && i.Status == InvitationStatus.Pending));

    public Task<Invitation?> GetForOwnerAsync(int invitationId, int vaultId, int ownerId, CancellationToken ct = default)
        => Task.FromResult(Items.FirstOrDefault(i => i.InvitationId == invitationId && i.VaultId == vaultId && i.Vault.OwnerId == ownerId));

    public Task<Invitation?> GetByTokenHashAsync(string tokenHash, CancellationToken ct = default)
        => Task.FromResult(Items.FirstOrDefault(i => i.TokenHash == tokenHash));

    public Task<IReadOnlyList<Invitation>> ListPendingForEmailAsync(string normalizedEmail, DateTime now, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<Invitation>>(Items
            .Where(i => i.Email == normalizedEmail && i.Status == InvitationStatus.Pending && i.ExpiresAt > now).ToList());

    public Task<Invitation?> GetForEmailAsync(int invitationId, string normalizedEmail, CancellationToken ct = default)
        => Task.FromResult(Items.FirstOrDefault(i => i.InvitationId == invitationId && i.Email == normalizedEmail));

    public Task<List<Invitation>> GetExpiredPendingAsync(DateTime now, int batchSize, CancellationToken ct = default)
        => Task.FromResult(Items.Where(i => i.Status == InvitationStatus.Pending && i.ExpiresAt <= now).Take(batchSize).ToList());

    public Task<DateTime?> GetLatestCreatedAtForOwnerAndEmailAsync(int ownerId, string normalizedEmail, CancellationToken ct = default)
        => Task.FromResult(Items.Where(i => i.InvitedByUserId == ownerId && i.Email == normalizedEmail)
            .Select(i => (DateTime?)i.CreatedAt).OrderByDescending(d => d).FirstOrDefault());

    public Task<int> CountCreatedByOwnerSinceAsync(int ownerId, DateTime since, CancellationToken ct = default)
        => Task.FromResult(Items.Count(i => i.InvitedByUserId == ownerId && i.CreatedAt >= since));

    public void Add(Invitation invitation)
    {
        if (invitation.InvitationId == 0)
        {
            invitation.InvitationId = _nextId++;
        }

        Items.Add(invitation);
    }
}
