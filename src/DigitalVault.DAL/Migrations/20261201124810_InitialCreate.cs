using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace DigitalVault.DAL.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ROLES",
                columns: table => new
                {
                    RoleId = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    RoleName = table.Column<string>(type: "character varying(50)", unicode: false, maxLength: 50, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ROLES", x => x.RoleId);
                });

            migrationBuilder.CreateTable(
                name: "SUBSCRIPTION_PLANS",
                columns: table => new
                {
                    PlanId = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    PlanName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    MaxVaults = table.Column<int>(type: "integer", nullable: false),
                    MaxStorageBytes = table.Column<long>(type: "bigint", nullable: false),
                    Price = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    DurationDays = table.Column<int>(type: "integer", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SUBSCRIPTION_PLANS", x => x.PlanId);
                });

            migrationBuilder.CreateTable(
                name: "USERS",
                columns: table => new
                {
                    UserId = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    FullName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Email = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    Phone = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", unicode: false, maxLength: 20, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_USERS", x => x.UserId);
                    table.CheckConstraint("CK_USERS_Status", "\"Status\" IN ('PendingVerification', 'Active', 'Locked', 'Disabled')");
                });

            migrationBuilder.CreateTable(
                name: "AUDIT_LOGS",
                columns: table => new
                {
                    LogId = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    UserId = table.Column<int>(type: "integer", nullable: true),
                    Action = table.Column<string>(type: "character varying(100)", unicode: false, maxLength: 100, nullable: false),
                    EntityType = table.Column<string>(type: "character varying(50)", unicode: false, maxLength: 50, nullable: true),
                    EntityId = table.Column<int>(type: "integer", nullable: true),
                    Timestamp = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    IPAddress = table.Column<string>(type: "character varying(45)", unicode: false, maxLength: 45, nullable: true),
                    Result = table.Column<string>(type: "character varying(20)", unicode: false, maxLength: 20, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AUDIT_LOGS", x => x.LogId);
                    table.ForeignKey(
                        name: "FK_AuditLogs_Users",
                        column: x => x.UserId,
                        principalTable: "USERS",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "AUTHENTICATIONS",
                columns: table => new
                {
                    AuthId = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    UserId = table.Column<int>(type: "integer", nullable: false),
                    PasswordHash = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    FailedLoginCount = table.Column<int>(type: "integer", nullable: false),
                    LockedUntil = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastLoginAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ConcurrencyStamp = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AUTHENTICATIONS", x => x.AuthId);
                    table.ForeignKey(
                        name: "FK_Auth_Users",
                        column: x => x.UserId,
                        principalTable: "USERS",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "DIGITAL_VAULTS",
                columns: table => new
                {
                    VaultId = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    OwnerId = table.Column<int>(type: "integer", nullable: false),
                    VaultName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", unicode: false, maxLength: 20, nullable: false),
                    HandoverInstructionsEncrypted = table.Column<byte[]>(type: "bytea", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ConcurrencyStamp = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DIGITAL_VAULTS", x => x.VaultId);
                    table.CheckConstraint("CK_DIGITAL_VAULTS_Status", "\"Status\" IN ('Draft', 'Active', 'UnderHandover', 'Released', 'Closed')");
                    table.ForeignKey(
                        name: "FK_Vaults_Users",
                        column: x => x.OwnerId,
                        principalTable: "USERS",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PROOF_OF_LIFE",
                columns: table => new
                {
                    CheckId = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    UserId = table.Column<int>(type: "integer", nullable: false),
                    FrequencyDays = table.Column<int>(type: "integer", nullable: false),
                    GracePeriodDays = table.Column<int>(type: "integer", nullable: false),
                    LastPingAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    NextPingDue = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", unicode: false, maxLength: 20, nullable: false),
                    MissedCount = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ConcurrencyStamp = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PROOF_OF_LIFE", x => x.CheckId);
                    table.CheckConstraint("CK_PROOF_OF_LIFE_Status", "\"Status\" IN ('Active', 'Warning', 'Triggered', 'Paused')");
                    table.ForeignKey(
                        name: "FK_ProofOfLife_Users",
                        column: x => x.UserId,
                        principalTable: "USERS",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "REFRESH_TOKENS",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    UserId = table.Column<int>(type: "integer", nullable: false),
                    TokenHash = table.Column<string>(type: "character(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: false),
                    FamilyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ExpiresAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    RevokedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RevokedReason = table.Column<string>(type: "character varying(30)", unicode: false, maxLength: 30, nullable: true),
                    ReplacedByTokenId = table.Column<int>(type: "integer", nullable: true),
                    ConcurrencyStamp = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_REFRESH_TOKENS", x => x.Id);
                    table.CheckConstraint("CK_REFRESH_TOKENS_Revoked", "((\"RevokedAt\" IS NULL) AND (\"RevokedReason\" IS NULL) OR (\"RevokedAt\" IS NOT NULL) AND (\"RevokedReason\" IS NOT NULL))");
                    table.CheckConstraint("CK_REFRESH_TOKENS_RevokedReason", "\"RevokedReason\" IN ('Rotated', 'Logout', 'ReuseDetected', 'PasswordChanged', 'AdminRevoked')");
                    table.ForeignKey(
                        name: "FK_RefreshTokens_ReplacedBy",
                        column: x => x.ReplacedByTokenId,
                        principalTable: "REFRESH_TOKENS",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_RefreshTokens_Users",
                        column: x => x.UserId,
                        principalTable: "USERS",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "TWO_FACTOR_AUTHS",
                columns: table => new
                {
                    TwoFactorId = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    UserId = table.Column<int>(type: "integer", nullable: false),
                    Method = table.Column<string>(type: "character varying(20)", unicode: false, maxLength: 20, nullable: false),
                    SecretEncrypted = table.Column<byte[]>(type: "bytea", maxLength: 256, nullable: true),
                    LastUsedTimeStep = table.Column<long>(type: "bigint", nullable: true),
                    IsEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ConcurrencyStamp = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TWO_FACTOR_AUTHS", x => x.TwoFactorId);
                    table.CheckConstraint("CK_TWO_FACTOR_AUTHS_Method", "\"Method\" IN ('Email', 'Totp')");
                    table.CheckConstraint("CK_TWO_FACTOR_AUTHS_SecretEncrypted", "(\"Method\" <> 'Totp' OR \"SecretEncrypted\" IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_2FA_Users",
                        column: x => x.UserId,
                        principalTable: "USERS",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "USER_ROLES",
                columns: table => new
                {
                    UserId = table.Column<int>(type: "integer", nullable: false),
                    RoleId = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_USER_ROLES", x => new { x.UserId, x.RoleId });
                    table.ForeignKey(
                        name: "FK_UserRoles_Roles",
                        column: x => x.RoleId,
                        principalTable: "ROLES",
                        principalColumn: "RoleId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_UserRoles_Users",
                        column: x => x.UserId,
                        principalTable: "USERS",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "USER_SUBSCRIPTIONS",
                columns: table => new
                {
                    SubscriptionId = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    UserId = table.Column<int>(type: "integer", nullable: false),
                    PlanId = table.Column<int>(type: "integer", nullable: false),
                    StartDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    EndDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", unicode: false, maxLength: 20, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_USER_SUBSCRIPTIONS", x => x.SubscriptionId);
                    table.ForeignKey(
                        name: "FK_UserSub_Plans",
                        column: x => x.PlanId,
                        principalTable: "SUBSCRIPTION_PLANS",
                        principalColumn: "PlanId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_UserSub_Users",
                        column: x => x.UserId,
                        principalTable: "USERS",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DIGITAL_ASSETS",
                columns: table => new
                {
                    AssetId = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    VaultId = table.Column<int>(type: "integer", nullable: false),
                    AssetName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    AssetType = table.Column<string>(type: "character varying(50)", unicode: false, maxLength: 50, nullable: false),
                    Description = table.Column<string>(type: "text", nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", unicode: false, maxLength: 20, nullable: false),
                    EncryptedPayload = table.Column<byte[]>(type: "bytea", nullable: true),
                    HandoverInstructionsEncrypted = table.Column<byte[]>(type: "bytea", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ConcurrencyStamp = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DIGITAL_ASSETS", x => x.AssetId);
                    table.CheckConstraint("CK_DIGITAL_ASSETS_Status", "\"Status\" IN ('Active', 'Revoked')");
                    table.ForeignKey(
                        name: "FK_Assets_Vaults",
                        column: x => x.VaultId,
                        principalTable: "DIGITAL_VAULTS",
                        principalColumn: "VaultId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "EXECUTOR_ASSIGNMENTS",
                columns: table => new
                {
                    ExecutorAssignmentId = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    VaultId = table.Column<int>(type: "integer", nullable: false),
                    ExecutorId = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", unicode: false, maxLength: 20, nullable: false),
                    AssignmentMethod = table.Column<string>(type: "character varying(20)", unicode: false, maxLength: 20, nullable: false),
                    CandidatePoolSize = table.Column<int>(type: "integer", nullable: true),
                    AssignedByUserId = table.Column<int>(type: "integer", nullable: true),
                    AssignedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    RespondedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    EndedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    EndReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ConcurrencyStamp = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EXECUTOR_ASSIGNMENTS", x => x.ExecutorAssignmentId);
                    table.CheckConstraint("CK_EXECUTOR_ASSIGNMENTS_AssignmentMethod", "\"AssignmentMethod\" IN ('OwnerNominated', 'SystemRandom', 'AdminReassigned')");
                    table.CheckConstraint("CK_EXECUTOR_ASSIGNMENTS_CandidatePoolSize", "((\"AssignmentMethod\" = 'SystemRandom') AND (\"CandidatePoolSize\" IS NOT NULL) AND (\"CandidatePoolSize\" >= 1) OR (\"AssignmentMethod\" <> 'SystemRandom') AND (\"CandidatePoolSize\" IS NULL))");
                    table.CheckConstraint("CK_EXECUTOR_ASSIGNMENTS_Status", "\"Status\" IN ('Pending', 'Active', 'Declined', 'Revoked', 'Replaced', 'Completed')");
                    table.ForeignKey(
                        name: "FK_ExecAssign_AssignedBy",
                        column: x => x.AssignedByUserId,
                        principalTable: "USERS",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ExecAssign_Users",
                        column: x => x.ExecutorId,
                        principalTable: "USERS",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ExecAssign_Vaults",
                        column: x => x.VaultId,
                        principalTable: "DIGITAL_VAULTS",
                        principalColumn: "VaultId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "HANDOVER_REQUESTS",
                columns: table => new
                {
                    RequestId = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    VaultId = table.Column<int>(type: "integer", nullable: false),
                    ExecutorId = table.Column<int>(type: "integer", nullable: false),
                    RequestType = table.Column<string>(type: "character varying(20)", unicode: false, maxLength: 20, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", unicode: false, maxLength: 20, nullable: false),
                    InitiatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    SubmittedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CompletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ConcurrencyStamp = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HANDOVER_REQUESTS", x => x.RequestId);
                    table.CheckConstraint("CK_HANDOVER_REQUESTS_RequestType", "\"RequestType\" IN ('Manual', 'ExecutorReport', 'DeadManSwitch', 'AdminOpened')");
                    table.CheckConstraint("CK_HANDOVER_REQUESTS_Status", "\"Status\" IN ('Pending_Executor', 'Draft', 'Pending_Legal', 'Additional_Info', 'Approved', 'In_Progress', 'Completed', 'Rejected', 'Declined', 'Cancelled')");
                    table.ForeignKey(
                        name: "FK_HandoverReq_Users",
                        column: x => x.ExecutorId,
                        principalTable: "USERS",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_HandoverReq_Vaults",
                        column: x => x.VaultId,
                        principalTable: "DIGITAL_VAULTS",
                        principalColumn: "VaultId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PAYMENT_TRANSACTIONS",
                columns: table => new
                {
                    TransactionId = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    UserId = table.Column<int>(type: "integer", nullable: false),
                    SubscriptionId = table.Column<int>(type: "integer", nullable: true),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    PaymentMethod = table.Column<string>(type: "character varying(50)", unicode: false, maxLength: 50, nullable: false),
                    TransactionCode = table.Column<string>(type: "character varying(100)", unicode: false, maxLength: 100, nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", unicode: false, maxLength: 20, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PAYMENT_TRANSACTIONS", x => x.TransactionId);
                    table.ForeignKey(
                        name: "FK_PayTrans_UserSub",
                        column: x => x.SubscriptionId,
                        principalTable: "USER_SUBSCRIPTIONS",
                        principalColumn: "SubscriptionId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PayTrans_Users",
                        column: x => x.UserId,
                        principalTable: "USERS",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ASSET_DOCUMENTS",
                columns: table => new
                {
                    DocumentId = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    AssetId = table.Column<int>(type: "integer", nullable: false),
                    FileName = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    DocumentType = table.Column<string>(type: "character varying(30)", unicode: false, maxLength: 30, nullable: false),
                    FileType = table.Column<string>(type: "character varying(50)", unicode: false, maxLength: 50, nullable: false),
                    StoragePath = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    IsEncrypted = table.Column<bool>(type: "boolean", nullable: false),
                    Sha256 = table.Column<string>(type: "character(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: false),
                    SizeBytes = table.Column<long>(type: "bigint", nullable: false),
                    UploadedBy = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", unicode: false, maxLength: 20, nullable: false),
                    UploadedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ASSET_DOCUMENTS", x => x.DocumentId);
                    table.CheckConstraint("CK_ASSET_DOCUMENTS_DocumentType", "\"DocumentType\" IN ('Will', 'OwnershipProof', 'Other')");
                    table.CheckConstraint("CK_ASSET_DOCUMENTS_SizeBytes", "\"SizeBytes\" > 0");
                    table.CheckConstraint("CK_ASSET_DOCUMENTS_Status", "\"Status\" IN ('Active', 'Revoked')");
                    table.ForeignKey(
                        name: "FK_AssetDocs_Assets",
                        column: x => x.AssetId,
                        principalTable: "DIGITAL_ASSETS",
                        principalColumn: "AssetId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AssetDocs_Users",
                        column: x => x.UploadedBy,
                        principalTable: "USERS",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "BENEFICIARY_ASSIGNMENTS",
                columns: table => new
                {
                    AssignmentId = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    AssetId = table.Column<int>(type: "integer", nullable: false),
                    BeneficiaryId = table.Column<int>(type: "integer", nullable: false),
                    Allocation = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", unicode: false, maxLength: 20, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ConcurrencyStamp = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BENEFICIARY_ASSIGNMENTS", x => x.AssignmentId);
                    table.CheckConstraint("CK_BENEFICIARY_ASSIGNMENTS_Allocation", "\"Allocation\" > 0 AND \"Allocation\" <= 100");
                    table.CheckConstraint("CK_BENEFICIARY_ASSIGNMENTS_Status", "\"Status\" IN ('Active', 'Revoked')");
                    table.ForeignKey(
                        name: "FK_BenAssign_Assets",
                        column: x => x.AssetId,
                        principalTable: "DIGITAL_ASSETS",
                        principalColumn: "AssetId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_BenAssign_Users",
                        column: x => x.BeneficiaryId,
                        principalTable: "USERS",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ENCRYPTION_KEYS",
                columns: table => new
                {
                    KeyId = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    AssetId = table.Column<int>(type: "integer", nullable: false),
                    EncryptedKey = table.Column<byte[]>(type: "bytea", nullable: false),
                    Algorithm = table.Column<string>(type: "character varying(50)", unicode: false, maxLength: 50, nullable: false),
                    KeyVersion = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", unicode: false, maxLength: 20, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    RotatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ENCRYPTION_KEYS", x => x.KeyId);
                    table.ForeignKey(
                        name: "FK_EncKeys_Assets",
                        column: x => x.AssetId,
                        principalTable: "DIGITAL_ASSETS",
                        principalColumn: "AssetId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CONVERSATIONS",
                columns: table => new
                {
                    ConversationId = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    RequestId = table.Column<int>(type: "integer", nullable: true),
                    Title = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Type = table.Column<string>(type: "character varying(20)", unicode: false, maxLength: 20, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CONVERSATIONS", x => x.ConversationId);
                    table.ForeignKey(
                        name: "FK_Conversations_HandoverRequests",
                        column: x => x.RequestId,
                        principalTable: "HANDOVER_REQUESTS",
                        principalColumn: "RequestId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "HANDOVER_DOCUMENTS",
                columns: table => new
                {
                    HandoverDocumentId = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    RequestId = table.Column<int>(type: "integer", nullable: false),
                    DocumentType = table.Column<string>(type: "character varying(30)", unicode: false, maxLength: 30, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", unicode: false, maxLength: 20, nullable: false),
                    FileName = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    FileType = table.Column<string>(type: "character varying(50)", unicode: false, maxLength: 50, nullable: false),
                    StoragePath = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    IsEncrypted = table.Column<bool>(type: "boolean", nullable: false),
                    Sha256 = table.Column<string>(type: "character(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: false),
                    SizeBytes = table.Column<long>(type: "bigint", nullable: false),
                    ReviewRound = table.Column<int>(type: "integer", nullable: false),
                    UploadedBy = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HANDOVER_DOCUMENTS", x => x.HandoverDocumentId);
                    table.CheckConstraint("CK_HANDOVER_DOCUMENTS_DocumentType", "\"DocumentType\" IN ('DeathCertificate', 'SupportingEvidence', 'AdditionalInformation', 'CompletionReport')");
                    table.CheckConstraint("CK_HANDOVER_DOCUMENTS_ReviewRound", "\"ReviewRound\" >= 0");
                    table.CheckConstraint("CK_HANDOVER_DOCUMENTS_SizeBytes", "\"SizeBytes\" > 0");
                    table.CheckConstraint("CK_HANDOVER_DOCUMENTS_Status", "\"Status\" IN ('Active', 'Superseded')");
                    table.ForeignKey(
                        name: "FK_HandoverDocs_Requests",
                        column: x => x.RequestId,
                        principalTable: "HANDOVER_REQUESTS",
                        principalColumn: "RequestId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_HandoverDocs_Users",
                        column: x => x.UploadedBy,
                        principalTable: "USERS",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "LEGAL_VERIFICATIONS",
                columns: table => new
                {
                    VerificationId = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    RequestId = table.Column<int>(type: "integer", nullable: false),
                    VerifierId = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", unicode: false, maxLength: 20, nullable: false),
                    Comment = table.Column<string>(type: "text", nullable: true),
                    SubmittedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ReviewedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ConcurrencyStamp = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LEGAL_VERIFICATIONS", x => x.VerificationId);
                    table.CheckConstraint("CK_LEGAL_VERIFICATIONS_Status", "\"Status\" IN ('Pending', 'Approved', 'Rejected', 'Additional_Info')");
                    table.ForeignKey(
                        name: "FK_LegalVerif_Requests",
                        column: x => x.RequestId,
                        principalTable: "HANDOVER_REQUESTS",
                        principalColumn: "RequestId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LegalVerif_Users",
                        column: x => x.VerifierId,
                        principalTable: "USERS",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "HANDOVER_CASES",
                columns: table => new
                {
                    HandoverId = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    RequestId = table.Column<int>(type: "integer", nullable: false),
                    AssignmentId = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", unicode: false, maxLength: 20, nullable: false),
                    CompletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ConcurrencyStamp = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HANDOVER_CASES", x => x.HandoverId);
                    table.CheckConstraint("CK_HANDOVER_CASES_Status", "\"Status\" IN ('Pending', 'In_Progress', 'Completed', 'Received', 'Cancelled')");
                    table.ForeignKey(
                        name: "FK_HandoverCases_Assignments",
                        column: x => x.AssignmentId,
                        principalTable: "BENEFICIARY_ASSIGNMENTS",
                        principalColumn: "AssignmentId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_HandoverCases_Requests",
                        column: x => x.RequestId,
                        principalTable: "HANDOVER_REQUESTS",
                        principalColumn: "RequestId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "MESSAGES",
                columns: table => new
                {
                    MessageId = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ConversationId = table.Column<int>(type: "integer", nullable: false),
                    SenderId = table.Column<int>(type: "integer", nullable: false),
                    Content = table.Column<string>(type: "text", nullable: false),
                    MessageType = table.Column<string>(type: "character varying(20)", unicode: false, maxLength: 20, nullable: false),
                    SentAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    IsRead = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MESSAGES", x => x.MessageId);
                    table.ForeignKey(
                        name: "FK_Messages_Conversations",
                        column: x => x.ConversationId,
                        principalTable: "CONVERSATIONS",
                        principalColumn: "ConversationId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Messages_Users",
                        column: x => x.SenderId,
                        principalTable: "USERS",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DIGITAL_SIGNATURES",
                columns: table => new
                {
                    SignatureId = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    VerificationId = table.Column<int>(type: "integer", nullable: false),
                    SignerId = table.Column<int>(type: "integer", nullable: false),
                    SignatureData = table.Column<string>(type: "text", nullable: false),
                    CertificateInfo = table.Column<string>(type: "text", nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", unicode: false, maxLength: 20, nullable: false),
                    SignedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DIGITAL_SIGNATURES", x => x.SignatureId);
                    table.ForeignKey(
                        name: "FK_Signatures_Users",
                        column: x => x.SignerId,
                        principalTable: "USERS",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Signatures_Verif",
                        column: x => x.VerificationId,
                        principalTable: "LEGAL_VERIFICATIONS",
                        principalColumn: "VerificationId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "BENEFICIARY_RECEIPTS",
                columns: table => new
                {
                    ReceiptId = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    HandoverId = table.Column<int>(type: "integer", nullable: false),
                    BeneficiaryId = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", unicode: false, maxLength: 20, nullable: false),
                    ConfirmationNote = table.Column<string>(type: "text", nullable: true),
                    ConfirmedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BENEFICIARY_RECEIPTS", x => x.ReceiptId);
                    table.ForeignKey(
                        name: "FK_Receipts_HandoverCases",
                        column: x => x.HandoverId,
                        principalTable: "HANDOVER_CASES",
                        principalColumn: "HandoverId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Receipts_Users",
                        column: x => x.BeneficiaryId,
                        principalTable: "USERS",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "NOTIFICATIONS",
                columns: table => new
                {
                    NotificationId = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    UserId = table.Column<int>(type: "integer", nullable: false),
                    HandoverId = table.Column<int>(type: "integer", nullable: true),
                    Type = table.Column<string>(type: "character varying(50)", unicode: false, maxLength: 50, nullable: false),
                    Title = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    Message = table.Column<string>(type: "text", nullable: false),
                    IsRead = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NOTIFICATIONS", x => x.NotificationId);
                    table.ForeignKey(
                        name: "FK_Notif_HandoverCases",
                        column: x => x.HandoverId,
                        principalTable: "HANDOVER_CASES",
                        principalColumn: "HandoverId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Notif_Users",
                        column: x => x.UserId,
                        principalTable: "USERS",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.InsertData(
                table: "ROLES",
                columns: new[] { "RoleId", "RoleName" },
                values: new object[,]
                {
                    { 1, "Admin" },
                    { 2, "Owner" },
                    { 3, "Executor" },
                    { 4, "Beneficiary" },
                    { 5, "LegalVerifier" }
                });

            migrationBuilder.CreateIndex(
                name: "IX_ASSET_DOCUMENTS_AssetId",
                table: "ASSET_DOCUMENTS",
                column: "AssetId");

            migrationBuilder.CreateIndex(
                name: "IX_ASSET_DOCUMENTS_UploadedBy",
                table: "ASSET_DOCUMENTS",
                column: "UploadedBy");

            migrationBuilder.CreateIndex(
                name: "IX_AUDIT_LOGS_UserId",
                table: "AUDIT_LOGS",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "UQ_AUTHENTICATIONS_UserId",
                table: "AUTHENTICATIONS",
                column: "UserId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BENEFICIARY_ASSIGNMENTS_AssetId",
                table: "BENEFICIARY_ASSIGNMENTS",
                column: "AssetId");

            migrationBuilder.CreateIndex(
                name: "IX_BENEFICIARY_ASSIGNMENTS_BeneficiaryId",
                table: "BENEFICIARY_ASSIGNMENTS",
                column: "BeneficiaryId");

            migrationBuilder.CreateIndex(
                name: "UQ_BENEFICIARY_ASSIGNMENTS_AssetId_BeneficiaryId_Active",
                table: "BENEFICIARY_ASSIGNMENTS",
                columns: new[] { "AssetId", "BeneficiaryId" },
                unique: true,
                filter: "\"Status\" = 'Active'");

            migrationBuilder.CreateIndex(
                name: "IX_BENEFICIARY_RECEIPTS_BeneficiaryId",
                table: "BENEFICIARY_RECEIPTS",
                column: "BeneficiaryId");

            migrationBuilder.CreateIndex(
                name: "UQ_BENEFICIARY_RECEIPTS_HandoverId",
                table: "BENEFICIARY_RECEIPTS",
                column: "HandoverId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CONVERSATIONS_RequestId",
                table: "CONVERSATIONS",
                column: "RequestId");

            migrationBuilder.CreateIndex(
                name: "IX_DIGITAL_ASSETS_VaultId",
                table: "DIGITAL_ASSETS",
                column: "VaultId");

            migrationBuilder.CreateIndex(
                name: "IX_DIGITAL_SIGNATURES_SignerId",
                table: "DIGITAL_SIGNATURES",
                column: "SignerId");

            migrationBuilder.CreateIndex(
                name: "IX_DIGITAL_SIGNATURES_VerificationId",
                table: "DIGITAL_SIGNATURES",
                column: "VerificationId");

            migrationBuilder.CreateIndex(
                name: "IX_DIGITAL_VAULTS_OwnerId",
                table: "DIGITAL_VAULTS",
                column: "OwnerId");

            migrationBuilder.CreateIndex(
                name: "UQ_ENCRYPTION_KEYS_AssetId_KeyVersion",
                table: "ENCRYPTION_KEYS",
                columns: new[] { "AssetId", "KeyVersion" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EXECUTOR_ASSIGNMENTS_AssignedByUserId",
                table: "EXECUTOR_ASSIGNMENTS",
                column: "AssignedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_EXECUTOR_ASSIGNMENTS_ExecutorId",
                table: "EXECUTOR_ASSIGNMENTS",
                column: "ExecutorId");

            migrationBuilder.CreateIndex(
                name: "IX_EXECUTOR_ASSIGNMENTS_VaultId",
                table: "EXECUTOR_ASSIGNMENTS",
                column: "VaultId");

            migrationBuilder.CreateIndex(
                name: "UQ_EXECUTOR_ASSIGNMENTS_VaultId_Open",
                table: "EXECUTOR_ASSIGNMENTS",
                column: "VaultId",
                unique: true,
                filter: "\"Status\" IN ('Pending', 'Active')");

            migrationBuilder.CreateIndex(
                name: "IX_HANDOVER_CASES_AssignmentId",
                table: "HANDOVER_CASES",
                column: "AssignmentId");

            migrationBuilder.CreateIndex(
                name: "UQ_HANDOVER_CASES_RequestId_AssignmentId",
                table: "HANDOVER_CASES",
                columns: new[] { "RequestId", "AssignmentId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_HANDOVER_DOCUMENTS_RequestId",
                table: "HANDOVER_DOCUMENTS",
                column: "RequestId");

            migrationBuilder.CreateIndex(
                name: "IX_HANDOVER_DOCUMENTS_UploadedBy",
                table: "HANDOVER_DOCUMENTS",
                column: "UploadedBy");

            migrationBuilder.CreateIndex(
                name: "UQ_HANDOVER_DOCUMENTS_RequestId_ActiveDeathCertificate",
                table: "HANDOVER_DOCUMENTS",
                column: "RequestId",
                unique: true,
                filter: "(\"DocumentType\" = 'DeathCertificate') AND (\"Status\" = 'Active')");

            migrationBuilder.CreateIndex(
                name: "IX_HANDOVER_REQUESTS_ExecutorId",
                table: "HANDOVER_REQUESTS",
                column: "ExecutorId");

            migrationBuilder.CreateIndex(
                name: "IX_HANDOVER_REQUESTS_VaultId",
                table: "HANDOVER_REQUESTS",
                column: "VaultId");

            migrationBuilder.CreateIndex(
                name: "UQ_HANDOVER_REQUESTS_VaultId_Open",
                table: "HANDOVER_REQUESTS",
                column: "VaultId",
                unique: true,
                filter: "\"Status\" IN ('Pending_Executor', 'Draft', 'Pending_Legal', 'Additional_Info', 'Approved', 'In_Progress')");

            migrationBuilder.CreateIndex(
                name: "IX_LEGAL_VERIFICATIONS_RequestId",
                table: "LEGAL_VERIFICATIONS",
                column: "RequestId");

            migrationBuilder.CreateIndex(
                name: "IX_LEGAL_VERIFICATIONS_VerifierId",
                table: "LEGAL_VERIFICATIONS",
                column: "VerifierId");

            migrationBuilder.CreateIndex(
                name: "IX_MESSAGES_ConversationId",
                table: "MESSAGES",
                column: "ConversationId");

            migrationBuilder.CreateIndex(
                name: "IX_MESSAGES_SenderId",
                table: "MESSAGES",
                column: "SenderId");

            migrationBuilder.CreateIndex(
                name: "IX_NOTIFICATIONS_HandoverId",
                table: "NOTIFICATIONS",
                column: "HandoverId");

            migrationBuilder.CreateIndex(
                name: "IX_NOTIFICATIONS_UserId",
                table: "NOTIFICATIONS",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_PAYMENT_TRANSACTIONS_SubscriptionId",
                table: "PAYMENT_TRANSACTIONS",
                column: "SubscriptionId");

            migrationBuilder.CreateIndex(
                name: "IX_PAYMENT_TRANSACTIONS_UserId",
                table: "PAYMENT_TRANSACTIONS",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "UQ_PROOF_OF_LIFE_UserId",
                table: "PROOF_OF_LIFE",
                column: "UserId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_REFRESH_TOKENS_FamilyId",
                table: "REFRESH_TOKENS",
                column: "FamilyId");

            migrationBuilder.CreateIndex(
                name: "IX_REFRESH_TOKENS_UserId",
                table: "REFRESH_TOKENS",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "UQ_REFRESH_TOKENS_ReplacedByTokenId",
                table: "REFRESH_TOKENS",
                column: "ReplacedByTokenId",
                unique: true,
                filter: "\"ReplacedByTokenId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "UQ_REFRESH_TOKENS_TokenHash",
                table: "REFRESH_TOKENS",
                column: "TokenHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UQ_ROLES_RoleName",
                table: "ROLES",
                column: "RoleName",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UQ_TWO_FACTOR_AUTHS_UserId_Method",
                table: "TWO_FACTOR_AUTHS",
                columns: new[] { "UserId", "Method" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_USER_ROLES_RoleId",
                table: "USER_ROLES",
                column: "RoleId");

            migrationBuilder.CreateIndex(
                name: "IX_USER_SUBSCRIPTIONS_PlanId",
                table: "USER_SUBSCRIPTIONS",
                column: "PlanId");

            migrationBuilder.CreateIndex(
                name: "IX_USER_SUBSCRIPTIONS_UserId",
                table: "USER_SUBSCRIPTIONS",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "UQ_USERS_Email",
                table: "USERS",
                column: "Email",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ASSET_DOCUMENTS");

            migrationBuilder.DropTable(
                name: "AUDIT_LOGS");

            migrationBuilder.DropTable(
                name: "AUTHENTICATIONS");

            migrationBuilder.DropTable(
                name: "BENEFICIARY_RECEIPTS");

            migrationBuilder.DropTable(
                name: "DIGITAL_SIGNATURES");

            migrationBuilder.DropTable(
                name: "ENCRYPTION_KEYS");

            migrationBuilder.DropTable(
                name: "EXECUTOR_ASSIGNMENTS");

            migrationBuilder.DropTable(
                name: "HANDOVER_DOCUMENTS");

            migrationBuilder.DropTable(
                name: "MESSAGES");

            migrationBuilder.DropTable(
                name: "NOTIFICATIONS");

            migrationBuilder.DropTable(
                name: "PAYMENT_TRANSACTIONS");

            migrationBuilder.DropTable(
                name: "PROOF_OF_LIFE");

            migrationBuilder.DropTable(
                name: "REFRESH_TOKENS");

            migrationBuilder.DropTable(
                name: "TWO_FACTOR_AUTHS");

            migrationBuilder.DropTable(
                name: "USER_ROLES");

            migrationBuilder.DropTable(
                name: "LEGAL_VERIFICATIONS");

            migrationBuilder.DropTable(
                name: "CONVERSATIONS");

            migrationBuilder.DropTable(
                name: "HANDOVER_CASES");

            migrationBuilder.DropTable(
                name: "USER_SUBSCRIPTIONS");

            migrationBuilder.DropTable(
                name: "ROLES");

            migrationBuilder.DropTable(
                name: "BENEFICIARY_ASSIGNMENTS");

            migrationBuilder.DropTable(
                name: "HANDOVER_REQUESTS");

            migrationBuilder.DropTable(
                name: "SUBSCRIPTION_PLANS");

            migrationBuilder.DropTable(
                name: "DIGITAL_ASSETS");

            migrationBuilder.DropTable(
                name: "DIGITAL_VAULTS");

            migrationBuilder.DropTable(
                name: "USERS");
        }
    }
}
