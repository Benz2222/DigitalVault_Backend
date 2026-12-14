using System;
using System.Collections.Generic;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DigitalVault.DAL.Context;

public partial class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options, TimeProvider? timeProvider = null)
        : base(options)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public virtual DbSet<AssetDocument> AssetDocuments { get; set; }

    public virtual DbSet<AuditLog> AuditLogs { get; set; }

    public virtual DbSet<Authentication> Authentications { get; set; }

    public virtual DbSet<BeneficiaryAssignment> BeneficiaryAssignments { get; set; }

    public virtual DbSet<BeneficiaryReceipt> BeneficiaryReceipts { get; set; }

    public virtual DbSet<Conversation> Conversations { get; set; }

    public virtual DbSet<DigitalAsset> DigitalAssets { get; set; }

    public virtual DbSet<DigitalSignature> DigitalSignatures { get; set; }

    public virtual DbSet<Vault> DigitalVaults { get; set; }

    public virtual DbSet<EncryptionKey> EncryptionKeys { get; set; }

    public virtual DbSet<ExecutorAssignment> ExecutorAssignments { get; set; }

    public virtual DbSet<HandoverCase> HandoverCases { get; set; }

    public virtual DbSet<HandoverDocument> HandoverDocuments { get; set; }

    public virtual DbSet<HandoverRequest> HandoverRequests { get; set; }

    public virtual DbSet<HandoverStatusHistory> HandoverStatusHistories { get; set; }

    public virtual DbSet<Invitation> Invitations { get; set; }

    public virtual DbSet<LegalVerification> LegalVerifications { get; set; }

    public virtual DbSet<Message> Messages { get; set; }

    public virtual DbSet<Notification> Notifications { get; set; }

    public virtual DbSet<OtpChallenge> OtpChallenges { get; set; }

    public virtual DbSet<PaymentTransaction> PaymentTransactions { get; set; }

    public virtual DbSet<ProofOfLife> ProofOfLives { get; set; }

    public virtual DbSet<RefreshToken> RefreshTokens { get; set; }

    public virtual DbSet<Role> Roles { get; set; }

    public virtual DbSet<SigningKey> SigningKeys { get; set; }

    public virtual DbSet<StoredFile> StoredFiles { get; set; }

    public virtual DbSet<SubscriptionPlan> SubscriptionPlans { get; set; }

    public virtual DbSet<TwoFactorAuth> TwoFactorAuths { get; set; }

    public virtual DbSet<TwoFactorRecoveryCode> TwoFactorRecoveryCodes { get; set; }

    public virtual DbSet<ExternalLogin> ExternalLogins { get; set; }

    public virtual DbSet<LoginChallenge> LoginChallenges { get; set; }

    public virtual DbSet<User> Users { get; set; }

    public virtual DbSet<UserSubscription> UserSubscriptions { get; set; }

    public virtual DbSet<ProfessionalProfile> ProfessionalProfiles { get; set; }

    public virtual DbSet<SystemSetting> SystemSettings { get; set; }

    public virtual DbSet<SecurityAlert> SecurityAlerts { get; set; }

    public virtual DbSet<IntegrationSetting> IntegrationSettings { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var sql = SqlDialect.For(Database.ProviderName);

        modelBuilder.Entity<AssetDocument>(entity =>
        {
            entity.HasKey(e => e.DocumentId);

            entity.ToTable("ASSET_DOCUMENTS", t =>
            {
                t.HasCheckConstraint("CK_ASSET_DOCUMENTS_Status", sql.InEnum<AssetDocumentStatus>(nameof(AssetDocument.Status)));
                t.HasCheckConstraint("CK_ASSET_DOCUMENTS_DocumentType", sql.InEnum<AssetDocumentType>(nameof(AssetDocument.DocumentType)));
                t.HasCheckConstraint("CK_ASSET_DOCUMENTS_SizeBytes", sql.Gt(nameof(AssetDocument.SizeBytes), 0));
            });

            entity.HasIndex(e => e.AssetId, "IX_ASSET_DOCUMENTS_AssetId");

            entity.HasIndex(e => e.UploadedBy, "IX_ASSET_DOCUMENTS_UploadedBy");

            entity.Property(e => e.FileName).HasMaxLength(255);
            entity.Property(e => e.FileType)
                .HasMaxLength(50)
                .IsUnicode(false);
            AsString(entity.Property(e => e.Status), 20);
            AsString(entity.Property(e => e.DocumentType), 30);
            entity.Property(e => e.Sha256).HasMaxLength(64).IsFixedLength().IsUnicode(false);
            entity.Property(e => e.StoragePath).HasMaxLength(500);

            entity.HasOne(d => d.Asset).WithMany(p => p.AssetDocuments)
                .HasForeignKey(d => d.AssetId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_AssetDocs_Assets");

            entity.HasOne(d => d.UploadedByNavigation).WithMany(p => p.AssetDocuments)
                .HasForeignKey(d => d.UploadedBy)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_AssetDocs_Users");
        });

        modelBuilder.Entity<AuditLog>(entity =>
        {
            entity.HasKey(e => e.LogId);

            entity.ToTable("AUDIT_LOGS");

            entity.HasIndex(e => e.UserId, "IX_AUDIT_LOGS_UserId");

            entity.Property(e => e.Action)
                .HasMaxLength(100)
                .IsUnicode(false);
            entity.Property(e => e.EntityType)
                .HasMaxLength(50)
                .IsUnicode(false);
            entity.Property(e => e.Ipaddress)
                .HasMaxLength(45)
                .IsUnicode(false)
                .HasColumnName("IPAddress");
            entity.Property(e => e.Result)
                .HasMaxLength(20)
                .IsUnicode(false);
            entity.Property(e => e.Details).HasMaxLength(1000);

            entity.HasOne(d => d.User).WithMany(p => p.AuditLogs)
                .HasForeignKey(d => d.UserId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_AuditLogs_Users");
        });

        modelBuilder.Entity<Authentication>(entity =>
        {
            entity.HasKey(e => e.AuthId);

            entity.ToTable("AUTHENTICATIONS");

            entity.HasIndex(e => e.UserId, "UQ_AUTHENTICATIONS_UserId").IsUnique();

            entity.Property(e => e.PasswordHash).HasMaxLength(255);
            ConcurrencyStamp(entity.Property(e => e.ConcurrencyStamp));

            entity.HasOne(d => d.User).WithOne(p => p.Authentication)
                .HasForeignKey<Authentication>(d => d.UserId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("FK_Auth_Users");
        });

        modelBuilder.Entity<BeneficiaryAssignment>(entity =>
        {
            entity.HasKey(e => e.AssignmentId);

            entity.ToTable("BENEFICIARY_ASSIGNMENTS", t =>
            {
                t.HasCheckConstraint("CK_BENEFICIARY_ASSIGNMENTS_Status", sql.InEnum<BeneficiaryAssignmentStatus>(nameof(BeneficiaryAssignment.Status)));
                t.HasCheckConstraint("CK_BENEFICIARY_ASSIGNMENTS_Allocation", sql.Range(nameof(BeneficiaryAssignment.Allocation), 0, 100));
            });

            entity.HasIndex(e => e.AssetId, "IX_BENEFICIARY_ASSIGNMENTS_AssetId");

            entity.HasIndex(e => e.BeneficiaryId, "IX_BENEFICIARY_ASSIGNMENTS_BeneficiaryId");

            entity.HasIndex(e => new { e.AssetId, e.BeneficiaryId }, "UQ_BENEFICIARY_ASSIGNMENTS_AssetId_BeneficiaryId_Active")
                .IsUnique()
                .HasFilter(sql.Eq(nameof(BeneficiaryAssignment.Status), nameof(BeneficiaryAssignmentStatus.Active)));

            entity.Property(e => e.Allocation).HasPrecision(5, 2);
            AsString(entity.Property(e => e.Status), 20);
            ConcurrencyStamp(entity.Property(e => e.ConcurrencyStamp));

            entity.HasOne(d => d.Asset).WithMany(p => p.BeneficiaryAssignments)
                .HasForeignKey(d => d.AssetId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_BenAssign_Assets");

            entity.HasOne(d => d.Beneficiary).WithMany(p => p.BeneficiaryAssignments)
                .HasForeignKey(d => d.BeneficiaryId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_BenAssign_Users");
        });

        modelBuilder.Entity<BeneficiaryReceipt>(entity =>
        {
            entity.HasKey(e => e.ReceiptId);

            entity.ToTable("BENEFICIARY_RECEIPTS", t =>
                t.HasCheckConstraint("CK_BENEFICIARY_RECEIPTS_Status", sql.InEnum<BeneficiaryReceiptStatus>(nameof(BeneficiaryReceipt.Status))));

            entity.HasIndex(e => e.BeneficiaryId, "IX_BENEFICIARY_RECEIPTS_BeneficiaryId");

            entity.HasIndex(e => e.HandoverId, "UQ_BENEFICIARY_RECEIPTS_HandoverId").IsUnique();

            AsString(entity.Property(e => e.Status), 20);

            entity.HasOne(d => d.Beneficiary).WithMany(p => p.BeneficiaryReceipts)
                .HasForeignKey(d => d.BeneficiaryId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_Receipts_Users");

            entity.HasOne(d => d.Handover).WithMany(p => p.BeneficiaryReceipts)
                .HasForeignKey(d => d.HandoverId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_Receipts_HandoverCases");
        });

        modelBuilder.Entity<Conversation>(entity =>
        {
            entity.ToTable("CONVERSATIONS", t =>
                t.HasCheckConstraint("CK_CONVERSATIONS_Type", sql.InEnum<ConversationType>(nameof(Conversation.Type))));

            entity.HasIndex(e => e.RequestId, "UQ_CONVERSATIONS_RequestId")
                .IsUnique()
                .HasFilter(sql.IsNotNull(nameof(Conversation.RequestId)));

            entity.Property(e => e.Title).HasMaxLength(100);
            AsString(entity.Property(e => e.Type), 20);

            entity.HasOne(d => d.Request).WithMany(p => p.Conversations)
                .HasForeignKey(d => d.RequestId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_Conversations_HandoverRequests");
        });

        modelBuilder.Entity<DigitalAsset>(entity =>
        {
            entity.HasKey(e => e.AssetId);

            entity.ToTable("DIGITAL_ASSETS", t =>
                t.HasCheckConstraint("CK_DIGITAL_ASSETS_Status", sql.InEnum<AssetStatus>(nameof(DigitalAsset.Status))));

            entity.HasIndex(e => e.VaultId, "IX_DIGITAL_ASSETS_VaultId");

            entity.Property(e => e.AssetName).HasMaxLength(100);
            entity.Property(e => e.AssetType)
                .HasMaxLength(50)
                .IsUnicode(false);
            AsString(entity.Property(e => e.Status), 20);
            ConcurrencyStamp(entity.Property(e => e.ConcurrencyStamp));

            entity.HasOne(d => d.Vault).WithMany(p => p.DigitalAssets)
                .HasForeignKey(d => d.VaultId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_Assets_Vaults");
        });

        modelBuilder.Entity<DigitalSignature>(entity =>
        {
            entity.HasKey(e => e.SignatureId);

            entity.ToTable("DIGITAL_SIGNATURES", t =>
            {
                t.HasCheckConstraint("CK_DIGITAL_SIGNATURES_Status", sql.InEnum<DigitalSignatureStatus>(nameof(DigitalSignature.Status)));
                t.HasCheckConstraint("CK_DIGITAL_SIGNATURES_Algorithm", sql.InEnum<SigningAlgorithm>(nameof(DigitalSignature.Algorithm)));
            });

            entity.HasIndex(e => e.SignerId, "IX_DIGITAL_SIGNATURES_SignerId");

            entity.HasIndex(e => e.SigningKeyId, "IX_DIGITAL_SIGNATURES_SigningKeyId");

            entity.HasIndex(e => e.VerificationId, "IX_DIGITAL_SIGNATURES_VerificationId");

            entity.HasIndex(e => e.VerificationId, "UQ_DIGITAL_SIGNATURES_VerificationId_Valid")
                .IsUnique()
                .HasFilter(sql.Eq(nameof(DigitalSignature.Status), nameof(DigitalSignatureStatus.Valid)));

            AsString(entity.Property(e => e.Algorithm), 30);
            entity.Property(e => e.SignedContentHash).HasMaxLength(64).IsFixedLength().IsUnicode(false);
            AsString(entity.Property(e => e.Status), 20);

            entity.HasOne(d => d.Signer).WithMany(p => p.DigitalSignatures)
                .HasForeignKey(d => d.SignerId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_Signatures_Users");

            entity.HasOne(d => d.SigningKey).WithMany(p => p.DigitalSignatures)
                .HasForeignKey(d => d.SigningKeyId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_Signatures_SigningKeys");

            entity.HasOne(d => d.Verification).WithMany(p => p.DigitalSignatures)
                .HasForeignKey(d => d.VerificationId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_Signatures_Verif");
        });

        modelBuilder.Entity<Vault>(entity =>
        {
            entity.HasKey(e => e.VaultId);

            entity.ToTable("DIGITAL_VAULTS", t =>
                t.HasCheckConstraint("CK_DIGITAL_VAULTS_Status", sql.InEnum<VaultStatus>(nameof(Vault.Status))));

            entity.HasIndex(e => e.OwnerId, "IX_DIGITAL_VAULTS_OwnerId");

            entity.Property(e => e.Description).HasMaxLength(500);
            AsString(entity.Property(e => e.Status), 20);
            entity.Property(e => e.VaultName).HasMaxLength(100);
            ConcurrencyStamp(entity.Property(e => e.ConcurrencyStamp));

            entity.HasOne(d => d.Owner).WithMany(p => p.DigitalVaults)
                .HasForeignKey(d => d.OwnerId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_Vaults_Users");
        });

        modelBuilder.Entity<EncryptionKey>(entity =>
        {
            entity.HasKey(e => e.KeyId);

            entity.ToTable("ENCRYPTION_KEYS");

            entity.HasIndex(e => new { e.AssetId, e.KeyVersion }, "UQ_ENCRYPTION_KEYS_AssetId_KeyVersion").IsUnique();

            entity.Property(e => e.Algorithm)
                .HasMaxLength(50)
                .IsUnicode(false);
            entity.Property(e => e.Status)
                .HasMaxLength(20)
                .IsUnicode(false);

            entity.HasOne(d => d.Asset).WithMany(p => p.EncryptionKeys)
                .HasForeignKey(d => d.AssetId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_EncKeys_Assets");
        });

        modelBuilder.Entity<ExecutorAssignment>(entity =>
        {
            entity.ToTable("EXECUTOR_ASSIGNMENTS", t =>
            {
                t.HasCheckConstraint("CK_EXECUTOR_ASSIGNMENTS_Status", sql.InEnum<ExecutorAssignmentStatus>(nameof(ExecutorAssignment.Status)));
                t.HasCheckConstraint("CK_EXECUTOR_ASSIGNMENTS_AssignmentMethod", sql.InEnum<ExecutorAssignmentMethod>(nameof(ExecutorAssignment.AssignmentMethod)));
                t.HasCheckConstraint(
                    "CK_EXECUTOR_ASSIGNMENTS_CandidatePoolSize",
                    SqlDialect.Or(
                        SqlDialect.And(
                            sql.Eq(nameof(ExecutorAssignment.AssignmentMethod), nameof(ExecutorAssignmentMethod.SystemRandom)),
                            sql.IsNotNull(nameof(ExecutorAssignment.CandidatePoolSize)),
                            sql.Gte(nameof(ExecutorAssignment.CandidatePoolSize), 1)),
                        SqlDialect.And(
                            sql.NotEq(nameof(ExecutorAssignment.AssignmentMethod), nameof(ExecutorAssignmentMethod.SystemRandom)),
                            sql.IsNull(nameof(ExecutorAssignment.CandidatePoolSize)))));
            });

            entity.HasIndex(e => new { e.ExecutorId, e.Status }, "IX_EXECUTOR_ASSIGNMENTS_ExecutorId_Status");

            entity.HasIndex(e => new { e.VaultId, e.ExecutorId }, "IX_EXECUTOR_ASSIGNMENTS_VaultId_ExecutorId");

            entity.HasIndex(e => new { e.Status, e.AcceptDeadline }, "IX_EXECUTOR_ASSIGNMENTS_Status_AcceptDeadline");

            entity.HasIndex(e => e.AssignedByUserId, "IX_EXECUTOR_ASSIGNMENTS_AssignedByUserId");

            entity.HasIndex(e => e.VaultId, "UQ_EXECUTOR_ASSIGNMENTS_VaultId_Open")
                .IsUnique()
                .HasFilter(sql.In(nameof(ExecutorAssignment.Status), StatusSets.OpenExecutorAssignment));

            AsString(entity.Property(e => e.Status), 20);
            AsString(entity.Property(e => e.AssignmentMethod), 20);
            entity.Property(e => e.EndReason).HasMaxLength(500);
            ConcurrencyStamp(entity.Property(e => e.ConcurrencyStamp));

            entity.HasOne(d => d.Executor).WithMany(p => p.ExecutorAssignments)
                .HasForeignKey(d => d.ExecutorId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_ExecAssign_Users");

            entity.HasOne(d => d.AssignedByUser).WithMany()
                .HasForeignKey(d => d.AssignedByUserId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_ExecAssign_AssignedBy");

            entity.HasOne(d => d.Vault).WithMany(p => p.ExecutorAssignments)
                .HasForeignKey(d => d.VaultId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_ExecAssign_Vaults");
        });

        modelBuilder.Entity<Invitation>(entity =>
        {
            entity.ToTable("INVITATIONS", t =>
            {
                t.HasCheckConstraint("CK_INVITATIONS_Status", sql.InEnum<InvitationStatus>(nameof(Invitation.Status)));
                t.HasCheckConstraint("CK_INVITATIONS_InvitationType", sql.InEnum<InvitationType>(nameof(Invitation.InvitationType)));
            });

            entity.HasIndex(e => e.TokenHash, "UQ_INVITATIONS_TokenHash").IsUnique();

            entity.HasIndex(e => e.Email, "IX_INVITATIONS_Email");

            // One Pending invitation per vault and type; a new one replaces (revokes) the old one first.
            entity.HasIndex(e => new { e.VaultId, e.InvitationType }, "UQ_INVITATIONS_VaultId_Type_Pending")
                .IsUnique()
                .HasFilter(sql.Eq(nameof(Invitation.Status), nameof(InvitationStatus.Pending)));

            entity.Property(e => e.Email).HasMaxLength(150);
            entity.Property(e => e.TokenHash).HasMaxLength(64).IsUnicode(false);
            AsString(entity.Property(e => e.InvitationType), 20);
            AsString(entity.Property(e => e.Status), 20);
            ConcurrencyStamp(entity.Property(e => e.ConcurrencyStamp));

            entity.HasOne(d => d.Vault).WithMany()
                .HasForeignKey(d => d.VaultId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_Invitations_Vaults");

            entity.HasOne(d => d.InvitedByUser).WithMany()
                .HasForeignKey(d => d.InvitedByUserId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_Invitations_InvitedBy");

            entity.HasOne(d => d.RespondedByUser).WithMany()
                .HasForeignKey(d => d.RespondedByUserId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_Invitations_RespondedBy");
        });

        modelBuilder.Entity<HandoverCase>(entity =>
        {
            entity.HasKey(e => e.HandoverId);

            entity.ToTable("HANDOVER_CASES", t =>
                t.HasCheckConstraint("CK_HANDOVER_CASES_Status", sql.InEnum<HandoverCaseStatus>(nameof(HandoverCase.Status))));

            entity.HasIndex(e => new { e.AssignmentId, e.Status }, "IX_HANDOVER_CASES_AssignmentId_Status");

            entity.HasIndex(e => new { e.RequestId, e.AssignmentId }, "UQ_HANDOVER_CASES_RequestId_AssignmentId").IsUnique();

            AsString(entity.Property(e => e.Status), 20);
            entity.Property(e => e.RevokedReason).HasMaxLength(1000);
            ConcurrencyStamp(entity.Property(e => e.ConcurrencyStamp));

            entity.HasOne(d => d.Assignment).WithMany(p => p.HandoverCases)
                .HasForeignKey(d => d.AssignmentId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_HandoverCases_Assignments");

            entity.HasOne(d => d.Request).WithMany(p => p.HandoverCases)
                .HasForeignKey(d => d.RequestId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_HandoverCases_Requests");
        });

        modelBuilder.Entity<HandoverDocument>(entity =>
        {
            entity.ToTable("HANDOVER_DOCUMENTS", t =>
            {
                t.HasCheckConstraint("CK_HANDOVER_DOCUMENTS_DocumentType", sql.InEnum<HandoverDocumentType>(nameof(HandoverDocument.DocumentType)));
                t.HasCheckConstraint("CK_HANDOVER_DOCUMENTS_Status", sql.InEnum<HandoverDocumentStatus>(nameof(HandoverDocument.Status)));
                t.HasCheckConstraint("CK_HANDOVER_DOCUMENTS_SizeBytes", sql.Gt(nameof(HandoverDocument.SizeBytes), 0));
                t.HasCheckConstraint("CK_HANDOVER_DOCUMENTS_ReviewRound", sql.Gte(nameof(HandoverDocument.ReviewRound), 0));
            });

            entity.HasIndex(e => e.RequestId, "IX_HANDOVER_DOCUMENTS_RequestId");

            entity.HasIndex(e => new { e.RequestId, e.DocumentType, e.Status }, "IX_HANDOVER_DOCUMENTS_Request_Type_Status");

            entity.HasIndex(e => e.UploadedBy, "IX_HANDOVER_DOCUMENTS_UploadedBy");

            entity.HasIndex(e => e.RequestId, "UQ_HANDOVER_DOCUMENTS_RequestId_ActiveDeathCertificate")
                .IsUnique()
                .HasFilter(SqlDialect.And(
                    sql.Eq(nameof(HandoverDocument.DocumentType), nameof(HandoverDocumentType.DeathCertificate)),
                    sql.Eq(nameof(HandoverDocument.Status), nameof(HandoverDocumentStatus.Active))));

            AsString(entity.Property(e => e.DocumentType), 30);
            AsString(entity.Property(e => e.Status), 20);
            entity.Property(e => e.FileName).HasMaxLength(255);
            entity.Property(e => e.FileType)
                .HasMaxLength(50)
                .IsUnicode(false);
            entity.Property(e => e.Sha256).HasMaxLength(64).IsFixedLength().IsUnicode(false);
            entity.Property(e => e.StoragePath).HasMaxLength(500);
            entity.Property(e => e.LastVerifiedSigner).HasMaxLength(200);
            entity.Property(e => e.LastVerifiedAlgorithm).HasMaxLength(50).IsUnicode(false);
            entity.Property(e => e.LastVerifiedProvider).HasMaxLength(100);

            entity.HasOne(d => d.Request).WithMany(p => p.HandoverDocuments)
                .HasForeignKey(d => d.RequestId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_HandoverDocs_Requests");

            entity.HasOne(d => d.UploadedByNavigation).WithMany(p => p.HandoverDocuments)
                .HasForeignKey(d => d.UploadedBy)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_HandoverDocs_Users");
        });

        modelBuilder.Entity<HandoverRequest>(entity =>
        {
            entity.HasKey(e => e.RequestId);

            entity.ToTable("HANDOVER_REQUESTS", t =>
            {
                t.HasCheckConstraint("CK_HANDOVER_REQUESTS_Status", sql.InEnum<HandoverRequestStatus>(nameof(HandoverRequest.Status)));
                t.HasCheckConstraint("CK_HANDOVER_REQUESTS_RequestType", sql.InEnum<HandoverRequestType>(nameof(HandoverRequest.RequestType)));
            });

            entity.HasIndex(e => e.CaseNumber, "UQ_HANDOVER_REQUESTS_CaseNumber").IsUnique();

            entity.HasIndex(e => new { e.ExecutorId, e.Status }, "IX_HANDOVER_REQUESTS_ExecutorId_Status");

            entity.HasIndex(e => new { e.VaultId, e.Status }, "IX_HANDOVER_REQUESTS_VaultId_Status");

            entity.HasIndex(e => new { e.Status, e.ExecutorAcceptDeadline }, "IX_HANDOVER_REQUESTS_Status_AcceptDeadline");

            entity.HasIndex(e => e.OpenedByUserId, "IX_HANDOVER_REQUESTS_OpenedByUserId");

            entity.HasIndex(e => e.CancelledByUserId, "IX_HANDOVER_REQUESTS_CancelledByUserId");

            entity.HasIndex(e => e.VaultId, "UQ_HANDOVER_REQUESTS_VaultId_Open")
                .IsUnique()
                .HasFilter(sql.In(nameof(HandoverRequest.Status), StatusSets.OpenHandoverRequest));

            entity.Property(e => e.CaseNumber).HasMaxLength(32).IsUnicode(false);
            AsString(entity.Property(e => e.RequestType), 20);
            AsString(entity.Property(e => e.Status), 20);
            entity.Property(e => e.DeclineReason).HasMaxLength(1000);
            entity.Property(e => e.CancelReason).HasMaxLength(1000);
            ConcurrencyStamp(entity.Property(e => e.ConcurrencyStamp));

            entity.HasOne(d => d.Executor).WithMany(p => p.HandoverRequests)
                .HasForeignKey(d => d.ExecutorId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_HandoverReq_Users");

            entity.HasOne(d => d.OpenedByUser).WithMany()
                .HasForeignKey(d => d.OpenedByUserId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_HandoverReq_OpenedBy");

            entity.HasOne(d => d.CancelledByUser).WithMany()
                .HasForeignKey(d => d.CancelledByUserId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_HandoverReq_CancelledBy");

            entity.HasOne(d => d.Vault).WithMany(p => p.HandoverRequests)
                .HasForeignKey(d => d.VaultId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_HandoverReq_Vaults");
        });

        modelBuilder.Entity<HandoverStatusHistory>(entity =>
        {
            entity.HasKey(e => e.HistoryId);

            entity.ToTable("HANDOVER_STATUS_HISTORY", t =>
            {
                t.HasCheckConstraint("CK_HANDOVER_STATUS_HISTORY_FromStatus", sql.InEnum<HandoverRequestStatus>(nameof(HandoverStatusHistory.FromStatus)));
                t.HasCheckConstraint("CK_HANDOVER_STATUS_HISTORY_ToStatus", sql.InEnum<HandoverRequestStatus>(nameof(HandoverStatusHistory.ToStatus)));
            });

            entity.HasIndex(e => new { e.RequestId, e.OccurredAt }, "IX_HANDOVER_STATUS_HISTORY_RequestId_OccurredAt");

            entity.HasIndex(e => e.ActorUserId, "IX_HANDOVER_STATUS_HISTORY_ActorUserId");

            AsString(entity.Property(e => e.FromStatus), 20);
            AsString(entity.Property(e => e.ToStatus), 20);
            entity.Property(e => e.Action).HasMaxLength(50).IsUnicode(false);
            entity.Property(e => e.ActorRole).HasMaxLength(50).IsUnicode(false);
            entity.Property(e => e.Reason).HasMaxLength(1000);

            entity.HasOne(d => d.Request).WithMany(p => p.StatusHistories)
                .HasForeignKey(d => d.RequestId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_HandoverHist_Requests");

            entity.HasOne(d => d.ActorUser).WithMany()
                .HasForeignKey(d => d.ActorUserId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_HandoverHist_ActorUsers");
        });

        modelBuilder.Entity<LegalVerification>(entity =>
        {
            entity.HasKey(e => e.VerificationId);

            entity.ToTable("LEGAL_VERIFICATIONS", t =>
            {
                t.HasCheckConstraint("CK_LEGAL_VERIFICATIONS_Status", sql.InEnum<LegalVerificationStatus>(nameof(LegalVerification.Status)));
                t.HasCheckConstraint("CK_LEGAL_VERIFICATIONS_AssignmentMethod", sql.InEnum<VerifierAssignmentMethod>(nameof(LegalVerification.AssignmentMethod)));
                t.HasCheckConstraint("CK_LEGAL_VERIFICATIONS_Round", sql.Gte(nameof(LegalVerification.Round), 1));
                t.HasCheckConstraint(
                    "CK_LEGAL_VERIFICATIONS_CandidatePoolSize",
                    SqlDialect.Or(
                        SqlDialect.And(
                            sql.Eq(nameof(LegalVerification.AssignmentMethod), nameof(VerifierAssignmentMethod.SystemRandom)),
                            sql.IsNotNull(nameof(LegalVerification.CandidatePoolSize)),
                            sql.Gte(nameof(LegalVerification.CandidatePoolSize), 1)),
                        SqlDialect.And(
                            sql.NotEq(nameof(LegalVerification.AssignmentMethod), nameof(VerifierAssignmentMethod.SystemRandom)),
                            sql.IsNull(nameof(LegalVerification.CandidatePoolSize)))));
            });

            entity.HasIndex(e => e.RequestId, "IX_LEGAL_VERIFICATIONS_RequestId");

            entity.HasIndex(e => new { e.VerifierId, e.Status }, "IX_LEGAL_VERIFICATIONS_VerifierId_Status");

            entity.HasIndex(e => e.AssignedByUserId, "IX_LEGAL_VERIFICATIONS_AssignedByUserId");

            entity.HasIndex(e => new { e.RequestId, e.Round }, "UQ_LEGAL_VERIFICATIONS_RequestId_Round").IsUnique();

            entity.HasIndex(e => e.RequestId, "UQ_LEGAL_VERIFICATIONS_RequestId_Pending")
                .IsUnique()
                .HasFilter(sql.Eq(nameof(LegalVerification.Status), nameof(LegalVerificationStatus.Pending)));

            AsString(entity.Property(e => e.Status), 20);
            AsString(entity.Property(e => e.AssignmentMethod), 30);
            entity.Property(e => e.SubmissionNote).HasMaxLength(1000);
            ConcurrencyStamp(entity.Property(e => e.ConcurrencyStamp));

            entity.HasOne(d => d.AssignedByUser).WithMany()
                .HasForeignKey(d => d.AssignedByUserId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_LegalVerif_AssignedBy");

            entity.HasOne(d => d.Request).WithMany(p => p.LegalVerifications)
                .HasForeignKey(d => d.RequestId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_LegalVerif_Requests");

            entity.HasOne(d => d.Verifier).WithMany(p => p.LegalVerifications)
                .HasForeignKey(d => d.VerifierId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_LegalVerif_Users");
        });

        modelBuilder.Entity<Message>(entity =>
        {
            entity.ToTable("MESSAGES", t =>
            {
                t.HasCheckConstraint("CK_MESSAGES_MessageType", sql.InEnum<MessageType>(nameof(Message.MessageType)));
                t.HasCheckConstraint(
                    "CK_MESSAGES_ContentOrDocument",
                    SqlDialect.Or(
                        sql.IsNotNull(nameof(Message.Content)),
                        sql.IsNotNull(nameof(Message.HandoverDocumentId))));
            });

            entity.HasIndex(e => new { e.ConversationId, e.SentAt }, "IX_MESSAGES_ConversationId_SentAt")
                .IsDescending(false, true);

            entity.HasIndex(e => e.HandoverDocumentId, "IX_MESSAGES_HandoverDocumentId")
                .HasFilter(sql.IsNotNull(nameof(Message.HandoverDocumentId)));

            entity.HasIndex(e => e.SenderId, "IX_MESSAGES_SenderId");

            entity.Property(e => e.Content).HasMaxLength(4000);
            AsString(entity.Property(e => e.MessageType), 20);

            entity.HasOne(d => d.Conversation).WithMany(p => p.Messages)
                .HasForeignKey(d => d.ConversationId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_Messages_Conversations");

            entity.HasOne(d => d.HandoverDocument).WithMany(p => p.Messages)
                .HasForeignKey(d => d.HandoverDocumentId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_Messages_HandoverDocuments");

            entity.HasOne(d => d.Sender).WithMany(p => p.Messages)
                .HasForeignKey(d => d.SenderId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_Messages_Users");
        });

        modelBuilder.Entity<Notification>(entity =>
        {
            entity.ToTable("NOTIFICATIONS");

            entity.HasIndex(e => new { e.UserId, e.IsRead, e.CreatedAt }, "IX_NOTIFICATIONS_UserId_IsRead_CreatedAt");

            entity.Property(e => e.RelatedEntityType)
                .HasMaxLength(50)
                .IsUnicode(false);
            entity.Property(e => e.Title).HasMaxLength(150);
            entity.Property(e => e.Type)
                .HasMaxLength(50)
                .IsUnicode(false);

            entity.HasOne(d => d.User).WithMany(p => p.Notifications)
                .HasForeignKey(d => d.UserId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_Notif_Users");
        });

        modelBuilder.Entity<PaymentTransaction>(entity =>
        {
            entity.HasKey(e => e.TransactionId);

            entity.ToTable("PAYMENT_TRANSACTIONS", t =>
            {
                t.HasCheckConstraint("CK_PAYMENT_TRANSACTIONS_Status", sql.InEnum<PaymentStatus>(nameof(PaymentTransaction.Status)));
                t.HasCheckConstraint(
                    "CK_PAYMENT_TRANSACTIONS_ConfirmedBy",
                    SqlDialect.Or(sql.IsNull(nameof(PaymentTransaction.ConfirmedBy)), sql.InEnum<PaymentConfirmedBy>(nameof(PaymentTransaction.ConfirmedBy))));
            });

            entity.HasIndex(e => e.SubscriptionId, "IX_PAYMENT_TRANSACTIONS_SubscriptionId");

            entity.HasIndex(e => e.UserId, "IX_PAYMENT_TRANSACTIONS_UserId");

            entity.HasIndex(e => e.PlanId, "IX_PAYMENT_TRANSACTIONS_PlanId");

            // Our reference sent to the payment provider is unique per method (review item B12).
            entity.HasIndex(e => new { e.PaymentMethod, e.TransactionCode }, "UQ_PAYMENT_TRANSACTIONS_Method_Code")
                .IsUnique()
                .HasFilter(sql.IsNotNull(nameof(PaymentTransaction.TransactionCode)));

            entity.Property(e => e.Amount).HasPrecision(18, 2);
            entity.Property(e => e.PaymentMethod)
                .HasMaxLength(50)
                .IsUnicode(false);
            AsString(entity.Property(e => e.Status), 20);
            entity.Property(e => e.TransactionCode)
                .HasMaxLength(100)
                .IsUnicode(false);
            entity.Property(e => e.ProviderTransactionNo)
                .HasMaxLength(50)
                .IsUnicode(false);
            entity.Property(e => e.ProviderResponseCode)
                .HasMaxLength(10)
                .IsUnicode(false);
            entity.Property(e => e.ProviderTransactionStatus)
                .HasMaxLength(10)
                .IsUnicode(false);
            entity.Property(e => e.BankCode)
                .HasMaxLength(20)
                .IsUnicode(false);
            AsString(entity.Property(e => e.ConfirmedBy), 20);
            ConcurrencyStamp(entity.Property(e => e.ConcurrencyStamp));

            entity.HasOne(d => d.Plan).WithMany(p => p.PaymentTransactions)
                .HasForeignKey(d => d.PlanId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_PayTrans_Plans");

            entity.HasOne(d => d.Subscription).WithMany(p => p.PaymentTransactions)
                .HasForeignKey(d => d.SubscriptionId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_PayTrans_UserSub");

            entity.HasOne(d => d.User).WithMany(p => p.PaymentTransactions)
                .HasForeignKey(d => d.UserId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_PayTrans_Users");
        });

        modelBuilder.Entity<ProofOfLife>(entity =>
        {
            entity.HasKey(e => e.CheckId);

            entity.ToTable("PROOF_OF_LIFE", t =>
                t.HasCheckConstraint("CK_PROOF_OF_LIFE_Status", sql.InEnum<ProofOfLifeStatus>(nameof(ProofOfLife.Status))));

            entity.HasIndex(e => e.UserId, "UQ_PROOF_OF_LIFE_UserId").IsUnique();

            entity.HasIndex(e => new { e.Status, e.NextPingDue }, "IX_PROOF_OF_LIFE_Status_NextPingDue");

            AsString(entity.Property(e => e.Status), 20);
            ConcurrencyStamp(entity.Property(e => e.ConcurrencyStamp));

            entity.HasOne(d => d.User).WithOne(p => p.ProofOfLife)
                .HasForeignKey<ProofOfLife>(d => d.UserId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_ProofOfLife_Users");
        });

        modelBuilder.Entity<OtpChallenge>(entity =>
        {
            entity.HasKey(e => e.OtpChallengeId);

            entity.ToTable("OTP_CHALLENGES", t =>
            {
                t.HasCheckConstraint("CK_OTP_CHALLENGES_Purpose", sql.InEnum<OtpPurpose>(nameof(OtpChallenge.Purpose)));
                t.HasCheckConstraint("CK_OTP_CHALLENGES_AttemptCount", sql.Gte(nameof(OtpChallenge.AttemptCount), 0));
            });

            entity.HasIndex(e => new { e.UserId, e.Purpose }, "IX_OTP_CHALLENGES_UserId_Purpose");

            AsString(entity.Property(e => e.Purpose), 30);
            entity.Property(e => e.CodeHash).HasMaxLength(64).IsFixedLength().IsUnicode(false);
            ConcurrencyStamp(entity.Property(e => e.ConcurrencyStamp));

            // Technical table owned by the user: removed together with the account (allowed cascade).
            entity.HasOne(d => d.User).WithMany()
                .HasForeignKey(d => d.UserId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("FK_OtpChallenges_Users");
        });

        modelBuilder.Entity<RefreshToken>(entity =>
        {
            entity.ToTable("REFRESH_TOKENS", t =>
            {
                t.HasCheckConstraint("CK_REFRESH_TOKENS_RevokedReason", sql.InEnum<RefreshTokenRevokedReason>(nameof(RefreshToken.RevokedReason)));
                t.HasCheckConstraint(
                    "CK_REFRESH_TOKENS_Revoked",
                    SqlDialect.Or(
                        SqlDialect.And(sql.IsNull(nameof(RefreshToken.RevokedAt)), sql.IsNull(nameof(RefreshToken.RevokedReason))),
                        SqlDialect.And(sql.IsNotNull(nameof(RefreshToken.RevokedAt)), sql.IsNotNull(nameof(RefreshToken.RevokedReason)))));
            });

            entity.HasIndex(e => e.TokenHash, "UQ_REFRESH_TOKENS_TokenHash").IsUnique();

            entity.HasIndex(e => e.UserId, "IX_REFRESH_TOKENS_UserId");

            entity.HasIndex(e => e.FamilyId, "IX_REFRESH_TOKENS_FamilyId");

            entity.HasIndex(e => e.ReplacedByTokenId, "UQ_REFRESH_TOKENS_ReplacedByTokenId")
                .IsUnique()
                .HasFilter(sql.IsNotNull(nameof(RefreshToken.ReplacedByTokenId)));

            entity.Property(e => e.TokenHash).HasMaxLength(64).IsFixedLength().IsUnicode(false);
            entity.Property(e => e.CreatedByIp).HasMaxLength(45).IsUnicode(false);
            entity.Property(e => e.UserAgent).HasMaxLength(256);
            AsString(entity.Property(e => e.RevokedReason), 30);
            ConcurrencyStamp(entity.Property(e => e.ConcurrencyStamp));

            entity.HasOne(d => d.User).WithMany(p => p.RefreshTokens)
                .HasForeignKey(d => d.UserId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("FK_RefreshTokens_Users");

            entity.HasOne<RefreshToken>().WithMany()
                .HasForeignKey(d => d.ReplacedByTokenId)
                .OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("FK_RefreshTokens_ReplacedBy");
        });

        modelBuilder.Entity<ExternalLogin>(entity =>
        {
            entity.HasKey(e => e.ExternalLoginId);

            entity.ToTable("EXTERNAL_LOGINS");

            entity.HasIndex(e => new { e.Provider, e.ProviderSubject }, "UQ_EXTERNAL_LOGINS_Provider_Subject").IsUnique();

            entity.HasIndex(e => new { e.UserId, e.Provider }, "UQ_EXTERNAL_LOGINS_UserId_Provider").IsUnique();

            entity.Property(e => e.Provider).HasMaxLength(30).IsUnicode(false);
            entity.Property(e => e.ProviderSubject).HasMaxLength(255).IsUnicode(false);

            // Technical table owned by the user: removed together with the account (allowed cascade).
            entity.HasOne(d => d.User).WithMany()
                .HasForeignKey(d => d.UserId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("FK_ExternalLogins_Users");
        });

        modelBuilder.Entity<LoginChallenge>(entity =>
        {
            entity.HasKey(e => e.LoginChallengeId);

            entity.ToTable("LOGIN_CHALLENGES", t =>
            {
                t.HasCheckConstraint("CK_LOGIN_CHALLENGES_Method", sql.InEnum<TwoFactorMethod>(nameof(LoginChallenge.Method)));
                t.HasCheckConstraint("CK_LOGIN_CHALLENGES_AttemptCount", sql.Gte(nameof(LoginChallenge.AttemptCount), 0));
            });

            entity.HasIndex(e => e.ChallengeHash, "UQ_LOGIN_CHALLENGES_ChallengeHash").IsUnique();

            entity.HasIndex(e => e.UserId, "IX_LOGIN_CHALLENGES_UserId");

            entity.Property(e => e.ChallengeHash).HasMaxLength(64).IsFixedLength().IsUnicode(false);
            AsString(entity.Property(e => e.Method), 20);
            ConcurrencyStamp(entity.Property(e => e.ConcurrencyStamp));

            entity.HasOne(d => d.User).WithMany()
                .HasForeignKey(d => d.UserId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("FK_LoginChallenges_Users");
        });

        modelBuilder.Entity<TwoFactorRecoveryCode>(entity =>
        {
            entity.HasKey(e => e.TwoFactorRecoveryCodeId);

            entity.ToTable("TWO_FACTOR_RECOVERY_CODES");

            entity.HasIndex(e => new { e.UserId, e.CodeHash }, "UQ_TWO_FACTOR_RECOVERY_CODES_UserId_CodeHash").IsUnique();

            entity.Property(e => e.CodeHash).HasMaxLength(64).IsFixedLength().IsUnicode(false);
            ConcurrencyStamp(entity.Property(e => e.ConcurrencyStamp));

            entity.HasOne(d => d.User).WithMany()
                .HasForeignKey(d => d.UserId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("FK_RecoveryCodes_Users");
        });

        modelBuilder.Entity<Role>(entity =>
        {
            entity.ToTable("ROLES");

            entity.HasIndex(e => e.RoleName, "UQ_ROLES_RoleName").IsUnique();

            entity.Property(e => e.RoleName)
                .HasMaxLength(50)
                .IsUnicode(false);

            entity.HasData(
                new Role { RoleId = 1, RoleName = "Admin" },
                new Role { RoleId = 2, RoleName = "Owner" },
                new Role { RoleId = 3, RoleName = "Executor" },
                new Role { RoleId = 4, RoleName = "Beneficiary" },
                new Role { RoleId = 5, RoleName = "LegalVerifier" });
        });

        modelBuilder.Entity<SigningKey>(entity =>
        {
            entity.HasKey(e => e.SigningKeyId);

            entity.ToTable("SIGNING_KEYS", t =>
            {
                t.HasCheckConstraint("CK_SIGNING_KEYS_Algorithm", sql.InEnum<SigningAlgorithm>(nameof(SigningKey.Algorithm)));
                t.HasCheckConstraint("CK_SIGNING_KEYS_Status", sql.InEnum<SigningKeyStatus>(nameof(SigningKey.Status)));
                t.HasCheckConstraint("CK_SIGNING_KEYS_KeyVersion", sql.Gte(nameof(SigningKey.KeyVersion), 1));
            });

            entity.HasIndex(e => new { e.UserId, e.KeyVersion }, "UQ_SIGNING_KEYS_UserId_KeyVersion").IsUnique();

            entity.HasIndex(e => e.UserId, "UQ_SIGNING_KEYS_UserId_Active")
                .IsUnique()
                .HasFilter(sql.Eq(nameof(SigningKey.Status), nameof(SigningKeyStatus.Active)));

            entity.HasIndex(e => e.PublicKeyFingerprint, "UQ_SIGNING_KEYS_PublicKeyFingerprint").IsUnique();

            AsString(entity.Property(e => e.Algorithm), 30);
            AsString(entity.Property(e => e.Status), 20);
            entity.Property(e => e.PublicKeyPem).HasMaxLength(4000).IsUnicode(false);
            entity.Property(e => e.PublicKeyFingerprint).HasMaxLength(64).IsFixedLength().IsUnicode(false);
            ConcurrencyStamp(entity.Property(e => e.ConcurrencyStamp));

            entity.HasOne(d => d.User).WithMany(p => p.SigningKeys)
                .HasForeignKey(d => d.UserId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_SigningKeys_Users");
        });

        modelBuilder.Entity<SubscriptionPlan>(entity =>
        {
            entity.HasKey(e => e.PlanId);

            entity.ToTable("SUBSCRIPTION_PLANS");

            entity.HasIndex(e => e.PlanName, "UQ_SUBSCRIPTION_PLANS_PlanName").IsUnique();

            entity.Property(e => e.PlanName).HasMaxLength(100);
            entity.Property(e => e.Price).HasPrecision(18, 2);

            // Free: the default plan of every Owner without an active paid subscription (DurationDays 0 = no expiry).
            entity.HasData(
                new SubscriptionPlan
                {
                    PlanId = 1, PlanName = "Free", MaxVaults = 1, MaxStorageBytes = 50L * 1024 * 1024,
                    Price = 0m, DurationDays = 0, IsActive = true, CreatedAt = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
                    UpdatedAt = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
                },
                new SubscriptionPlan
                {
                    PlanId = 2, PlanName = "Premium", MaxVaults = 10, MaxStorageBytes = 2L * 1024 * 1024 * 1024,
                    Price = 99000m, DurationDays = 30, IsActive = true, CreatedAt = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
                    UpdatedAt = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
                });
        });

        modelBuilder.Entity<TwoFactorAuth>(entity =>
        {
            entity.HasKey(e => e.TwoFactorId);

            entity.ToTable("TWO_FACTOR_AUTHS", t =>
            {
                t.HasCheckConstraint("CK_TWO_FACTOR_AUTHS_Method", sql.InEnum<TwoFactorMethod>(nameof(TwoFactorAuth.Method)));
                t.HasCheckConstraint(
                    "CK_TWO_FACTOR_AUTHS_SecretEncrypted",
                    SqlDialect.Or(
                        sql.NotEq(nameof(TwoFactorAuth.Method), nameof(TwoFactorMethod.Totp)),
                        sql.IsNotNull(nameof(TwoFactorAuth.SecretEncrypted))));
                t.HasCheckConstraint("CK_TWO_FACTOR_AUTHS_FailedCount", sql.Gte(nameof(TwoFactorAuth.FailedCount), 0));
            });

            entity.HasIndex(e => new { e.UserId, e.Method }, "UQ_TWO_FACTOR_AUTHS_UserId_Method").IsUnique();

            // At most one enabled method per user (pending, disabled rows are not constrained).
            entity.HasIndex(e => e.UserId, "UQ_TWO_FACTOR_AUTHS_UserId_Enabled")
                .IsUnique()
                .HasFilter(sql.IsTrue(nameof(TwoFactorAuth.IsEnabled)));

            AsString(entity.Property(e => e.Method), 20);
            entity.Property(e => e.SecretEncrypted).HasMaxLength(256);
            ConcurrencyStamp(entity.Property(e => e.ConcurrencyStamp));

            entity.HasOne(d => d.User).WithMany(p => p.TwoFactorAuths)
                .HasForeignKey(d => d.UserId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("FK_2FA_Users");
        });

        modelBuilder.Entity<User>(entity =>
        {
            entity.ToTable("USERS", t =>
                t.HasCheckConstraint("CK_USERS_Status", sql.InEnum<UserStatus>(nameof(User.Status))));

            entity.HasIndex(e => e.Email, "UQ_USERS_Email").IsUnique();

            entity.Property(e => e.Email).HasMaxLength(150);
            entity.Property(e => e.FullName).HasMaxLength(100);
            entity.Property(e => e.Phone).HasMaxLength(20);
            AsString(entity.Property(e => e.Status), 20);

            entity.HasMany(d => d.Roles).WithMany(p => p.Users)
                .UsingEntity<Dictionary<string, object>>(
                    "UserRole",
                    r => r.HasOne<Role>().WithMany()
                        .HasForeignKey("RoleId")
                        .OnDelete(DeleteBehavior.Restrict)
                        .HasConstraintName("FK_UserRoles_Roles"),
                    l => l.HasOne<User>().WithMany()
                        .HasForeignKey("UserId")
                        .OnDelete(DeleteBehavior.Cascade)
                        .HasConstraintName("FK_UserRoles_Users"),
                    j =>
                    {
                        j.HasKey("UserId", "RoleId");
                        j.ToTable("USER_ROLES");
                        j.HasIndex(new[] { "RoleId" }, "IX_USER_ROLES_RoleId");
                    });
        });

        modelBuilder.Entity<UserSubscription>(entity =>
        {
            entity.HasKey(e => e.SubscriptionId);

            entity.ToTable("USER_SUBSCRIPTIONS", t =>
            {
                t.HasCheckConstraint("CK_USER_SUBSCRIPTIONS_Status", sql.InEnum<UserSubscriptionStatus>(nameof(UserSubscription.Status)));
                t.HasCheckConstraint("CK_USER_SUBSCRIPTIONS_Source", sql.InEnum<SubscriptionSource>(nameof(UserSubscription.Source)));
            });

            entity.HasIndex(e => e.PlanId, "IX_USER_SUBSCRIPTIONS_PlanId");

            entity.HasIndex(e => e.UserId, "IX_USER_SUBSCRIPTIONS_UserId");

            AsString(entity.Property(e => e.Status), 20);
            AsString(entity.Property(e => e.Source), 20);
            ConcurrencyStamp(entity.Property(e => e.ConcurrencyStamp));

            entity.HasOne(d => d.Plan).WithMany(p => p.UserSubscriptions)
                .HasForeignKey(d => d.PlanId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_UserSub_Plans");

            entity.HasOne(d => d.User).WithMany(p => p.UserSubscriptions)
                .HasForeignKey(d => d.UserId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_UserSub_Users");
        });

        modelBuilder.Entity<StoredFile>(entity =>
        {
            entity.HasKey(e => e.StorageKey);

            entity.ToTable("STORED_FILES");

            entity.Property(e => e.StorageKey)
                .HasMaxLength(64)
                .IsUnicode(false)
                .ValueGeneratedNever();
            entity.Property(e => e.Content).IsRequired();
        });

        modelBuilder.Entity<ProfessionalProfile>(entity =>
        {
            entity.HasKey(e => e.UserId);

            entity.ToTable("PROFESSIONAL_PROFILES", t =>
            {
                t.HasCheckConstraint("CK_PROFESSIONAL_PROFILES_ProfessionType", sql.InEnum<ProfessionalType>(nameof(ProfessionalProfile.ProfessionType)));
                t.HasCheckConstraint("CK_PROFESSIONAL_PROFILES_MaxActiveCases", sql.Gte(nameof(ProfessionalProfile.MaxActiveCases), 1));
            });

            entity.HasIndex(e => e.VerifiedBy, "IX_PROFESSIONAL_PROFILES_VerifiedBy");

            entity.Property(e => e.UserId).ValueGeneratedNever();
            AsString(entity.Property(e => e.ProfessionType), 20);
            entity.Property(e => e.LicenseNumber).HasMaxLength(100);
            entity.Property(e => e.Organization).HasMaxLength(150);

            entity.HasOne(d => d.User).WithOne(p => p.ProfessionalProfile)
                .HasForeignKey<ProfessionalProfile>(d => d.UserId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_ProfProfiles_Users");

            entity.HasOne(d => d.VerifiedByNavigation).WithMany()
                .HasForeignKey(d => d.VerifiedBy)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_ProfProfiles_Verifier");
        });

        modelBuilder.Entity<SystemSetting>(entity =>
        {
            entity.HasKey(e => e.Key);

            entity.ToTable("SYSTEM_SETTINGS");

            entity.HasIndex(e => e.UpdatedBy, "IX_SYSTEM_SETTINGS_UpdatedBy");

            entity.Property(e => e.Key)
                .HasMaxLength(100)
                .IsUnicode(false)
                .ValueGeneratedNever();
            entity.Property(e => e.Value).HasMaxLength(2000);

            entity.HasOne(d => d.UpdatedByNavigation).WithMany()
                .HasForeignKey(d => d.UpdatedBy)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_SysSettings_Users");
        });

        modelBuilder.Entity<SecurityAlert>(entity =>
        {
            entity.HasKey(e => e.AlertId);

            entity.ToTable("SECURITY_ALERTS", t =>
            {
                t.HasCheckConstraint("CK_SECURITY_ALERTS_Severity", sql.InEnum<SecurityAlertSeverity>(nameof(SecurityAlert.Severity)));
                t.HasCheckConstraint("CK_SECURITY_ALERTS_Status", sql.InEnum<SecurityAlertStatus>(nameof(SecurityAlert.Status)));
            });

            entity.HasIndex(e => new { e.Status, e.Severity }, "IX_SECURITY_ALERTS_Status_Severity");
            entity.HasIndex(e => e.UserId, "IX_SECURITY_ALERTS_UserId");
            entity.HasIndex(e => e.VaultId, "IX_SECURITY_ALERTS_VaultId");
            entity.HasIndex(e => e.ResolvedBy, "IX_SECURITY_ALERTS_ResolvedBy");

            entity.Property(e => e.RuleCode)
                .HasMaxLength(60)
                .IsUnicode(false);
            AsString(entity.Property(e => e.Severity), 20);
            AsString(entity.Property(e => e.Status), 20);
            entity.Property(e => e.Details).HasMaxLength(1000);
            entity.Property(e => e.ResolutionNote).HasMaxLength(1000);

            entity.HasOne(d => d.User).WithMany()
                .HasForeignKey(d => d.UserId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_SecAlerts_Users");

            entity.HasOne(d => d.Vault).WithMany()
                .HasForeignKey(d => d.VaultId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_SecAlerts_Vaults");

            entity.HasOne(d => d.ResolvedByNavigation).WithMany()
                .HasForeignKey(d => d.ResolvedBy)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_SecAlerts_Resolvers");
        });

        modelBuilder.Entity<IntegrationSetting>(entity =>
        {
            entity.HasKey(e => e.Code);

            entity.ToTable("INTEGRATION_SETTINGS");

            entity.Property(e => e.Code)
                .HasMaxLength(40)
                .IsUnicode(false)
                .ValueGeneratedNever();
            entity.Property(e => e.DisplayName).HasMaxLength(100);
            entity.Property(e => e.Provider).HasMaxLength(100);
            entity.Property(e => e.LastCheckStatus)
                .HasMaxLength(30)
                .IsUnicode(false);
        });

        OnModelCreatingPartial(modelBuilder);
    }

    private static PropertyBuilder<T> AsString<T>(PropertyBuilder<T> property, int maxLength)
        => property.HasConversion<string>().HasMaxLength(maxLength).IsUnicode(false);

    private static PropertyBuilder<Guid> ConcurrencyStamp(PropertyBuilder<Guid> property)
        => property.IsConcurrencyToken().ValueGeneratedNever();

    partial void OnModelCreatingPartial(ModelBuilder modelBuilder);
}
