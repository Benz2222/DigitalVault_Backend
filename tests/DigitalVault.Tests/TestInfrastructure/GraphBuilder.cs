using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;

namespace DigitalVault.Tests.TestInfrastructure;

/// <summary>
/// Creates valid entity graphs (every NOT NULL column set, no DB defaults exist any more). <c>New*</c> methods return unsaved
/// entities so a test can mutate them into an invalid state; <see cref="SaveAsync{T}"/> persists through a throw-away context.
/// </summary>
public sealed class GraphBuilder
{
    public static readonly DateTime T0 = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    private readonly Func<TestDbContext> _createContext;

    public GraphBuilder(Func<TestDbContext> createContext)
    {
        _createContext = createContext;
    }

    public static string Unique() => Guid.NewGuid().ToString("N");

    /// <summary>64 lowercase hex characters (SHA-256 shaped), unique per call.</summary>
    public static string Hash64() => Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");

    public async Task<T> SaveAsync<T>(T entity)
        where T : class
    {
        await using var ctx = _createContext();
        ctx.Add(entity);
        await ctx.SaveChangesAsync();
        return entity;
    }

    // ---- unsaved factories ----

    public static User NewUser(UserStatus status = UserStatus.Active) => new()
    {
        FullName = "Test User",
        Email = $"u{Unique()}@example.test",
        Status = status,
    };

    public static Authentication NewAuthentication(int userId) => new() { UserId = userId, PasswordHash = "hash" };

    public static TwoFactorAuth NewTwoFactor(int userId, TwoFactorMethod method = TwoFactorMethod.Email) => new()
    {
        UserId = userId,
        Method = method,
        SecretEncrypted = method == TwoFactorMethod.Totp ? [1, 2, 3] : null,
        IsEnabled = true,
    };

    public static RefreshToken NewRefreshToken(int userId, Guid? familyId = null) => new()
    {
        UserId = userId,
        TokenHash = Hash64(),
        FamilyId = familyId ?? Guid.NewGuid(),
        ExpiresAt = T0.AddDays(7),
    };

    public static Vault NewVault(int ownerId, VaultStatus status = VaultStatus.Active) => new()
    {
        OwnerId = ownerId,
        VaultName = "Vault " + Unique(),
        Status = status,
    };

    public static DigitalAsset NewAsset(int vaultId, AssetStatus status = AssetStatus.Active) => new()
    {
        VaultId = vaultId,
        AssetName = "Asset " + Unique(),
        AssetType = "Account",
        Status = status,
    };

    public static EncryptionKey NewEncryptionKey(int assetId, int keyVersion = 1) => new()
    {
        AssetId = assetId,
        EncryptedKey = [0x01, 0x02, 0x03],
        Algorithm = "AES-256-GCM",
        KeyVersion = keyVersion,
        Status = "Active",
    };

    public static AssetDocument NewAssetDocument(int assetId, int uploadedBy) => new()
    {
        AssetId = assetId,
        FileName = "f.pdf",
        DocumentType = AssetDocumentType.Will,
        FileType = "application/pdf",
        StoragePath = "p/" + Unique(),
        Sha256 = Hash64(),
        SizeBytes = 10,
        UploadedBy = uploadedBy,
        Status = AssetDocumentStatus.Active,
        UploadedAt = T0,
    };

    public static BeneficiaryAssignment NewBeneficiaryAssignment(int assetId, int beneficiaryId, decimal allocation = 50m,
        BeneficiaryAssignmentStatus status = BeneficiaryAssignmentStatus.Active) => new()
    {
        AssetId = assetId,
        BeneficiaryId = beneficiaryId,
        Allocation = allocation,
        Status = status,
    };

    public static ExecutorAssignment NewExecutorAssignment(int vaultId, int executorId,
        ExecutorAssignmentStatus status = ExecutorAssignmentStatus.Pending,
        ExecutorAssignmentMethod method = ExecutorAssignmentMethod.OwnerNominated) => new()
    {
        VaultId = vaultId,
        ExecutorId = executorId,
        Status = status,
        AssignmentMethod = method,
        CandidatePoolSize = method == ExecutorAssignmentMethod.SystemRandom ? 3 : null,
        AssignedAt = T0,
    };

    public static HandoverRequest NewHandoverRequest(int vaultId, int executorId,
        HandoverRequestStatus status = HandoverRequestStatus.Draft) => new()
    {
        VaultId = vaultId,
        ExecutorId = executorId,
        CaseNumber = "CASE-" + Unique()[..12],
        RequestType = HandoverRequestType.ExecutorReport,
        Status = status,
        InitiatedAt = T0,
    };

    public static HandoverCase NewHandoverCase(int requestId, int assignmentId) => new()
    {
        RequestId = requestId,
        AssignmentId = assignmentId,
        Status = HandoverCaseStatus.Pending,
    };

    public static HandoverDocument NewHandoverDocument(int requestId, int uploadedBy,
        HandoverDocumentType type = HandoverDocumentType.DeathCertificate,
        HandoverDocumentStatus status = HandoverDocumentStatus.Active) => new()
    {
        RequestId = requestId,
        DocumentType = type,
        Status = status,
        FileName = "dc.pdf",
        FileType = "application/pdf",
        StoragePath = "p/" + Unique(),
        Sha256 = Hash64(),
        SizeBytes = 10,
        ReviewRound = 0,
        UploadedBy = uploadedBy,
    };

    public static LegalVerification NewLegalVerification(int requestId, int verifierId) => new()
    {
        RequestId = requestId,
        VerifierId = verifierId,
        Round = 1,
        Status = LegalVerificationStatus.Pending,
        AssignmentMethod = VerifierAssignmentMethod.SystemRandom,
        CandidatePoolSize = 1,
        SubmittedAt = T0,
    };

    public static BeneficiaryReceipt NewReceipt(int handoverId, int beneficiaryId) => new()
    {
        HandoverId = handoverId,
        BeneficiaryId = beneficiaryId,
        Status = BeneficiaryReceiptStatus.Confirmed,
        ConfirmedAt = T0,
    };

    public static ProofOfLife NewProofOfLife(int userId) => new()
    {
        UserId = userId,
        FrequencyDays = 90,
        GracePeriodDays = 30,
        LastPingAt = T0,
        NextPingDue = T0.AddDays(90),
        Status = ProofOfLifeStatus.Active,
    };

    public static AuditLog NewAuditLog(int? userId = null) => new()
    {
        UserId = userId,
        Action = "TestAction",
        Result = "Success",
        Timestamp = T0,
    };

    public static Conversation NewConversation(int? requestId) => new()
    {
        RequestId = requestId,
        Title = requestId.HasValue ? $"Case {requestId.Value}" : "General",
        Type = ConversationType.HandoverReview,
    };

    public static Message NewMessage(
        int conversationId,
        int senderId,
        string? content = "Hello",
        int? handoverDocumentId = null) => new()
    {
        ConversationId = conversationId,
        SenderId = senderId,
        Content = content,
        HandoverDocumentId = handoverDocumentId,
        MessageType = (content is not null, handoverDocumentId is not null) switch
        {
            (true, true) => MessageType.TextWithAttachment,
            (false, true) => MessageType.Attachment,
            _ => MessageType.Text,
        },
        SentAt = T0,
        IsRead = false,
    };

    // ---- saved convenience graph builders ----

    public Task<User> UserAsync(UserStatus status = UserStatus.Active) => SaveAsync(NewUser(status));

    public async Task<Vault> VaultAsync(int? ownerId = null)
    {
        var owner = ownerId ?? (await UserAsync()).UserId;
        return await SaveAsync(NewVault(owner));
    }

    public async Task<(User Owner, Vault Vault, DigitalAsset Asset)> AssetGraphAsync()
    {
        var owner = await UserAsync();
        var vault = await SaveAsync(NewVault(owner.UserId));
        var asset = await SaveAsync(NewAsset(vault.VaultId));
        return (owner, vault, asset);
    }

    public async Task<(User Owner, User Executor, Vault Vault, HandoverRequest Request)> RequestGraphAsync(
        HandoverRequestStatus status = HandoverRequestStatus.Draft)
    {
        var owner = await UserAsync();
        var executor = await UserAsync();
        var vault = await SaveAsync(NewVault(owner.UserId));
        var request = await SaveAsync(NewHandoverRequest(vault.VaultId, executor.UserId, status));
        return (owner, executor, vault, request);
    }

    public async Task<(User Owner, User Executor, User Beneficiary, Vault Vault, DigitalAsset Asset, HandoverRequest Request, BeneficiaryAssignment Allocation)>
        CaseGraphAsync()
    {
        var owner = await UserAsync();
        var executor = await UserAsync();
        var beneficiary = await UserAsync();
        var vault = await SaveAsync(NewVault(owner.UserId));
        var asset = await SaveAsync(NewAsset(vault.VaultId));
        var request = await SaveAsync(NewHandoverRequest(vault.VaultId, executor.UserId));
        var allocation = await SaveAsync(NewBeneficiaryAssignment(asset.AssetId, beneficiary.UserId));
        return (owner, executor, beneficiary, vault, asset, request, allocation);
    }
}
