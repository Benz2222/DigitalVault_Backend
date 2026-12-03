using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace DigitalVault.DAL.Migrations
{
    /// <inheritdoc />
    public partial class AddExecutorLegalHandoverSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Notif_HandoverCases",
                table: "NOTIFICATIONS");

            migrationBuilder.DropCheckConstraint(
                name: "CK_OTP_CHALLENGES_Purpose",
                table: "OTP_CHALLENGES");

            migrationBuilder.DropIndex(
                name: "IX_NOTIFICATIONS_HandoverId",
                table: "NOTIFICATIONS");

            migrationBuilder.DropIndex(
                name: "IX_NOTIFICATIONS_UserId",
                table: "NOTIFICATIONS");

            migrationBuilder.DropIndex(
                name: "IX_MESSAGES_ConversationId",
                table: "MESSAGES");

            migrationBuilder.DropIndex(
                name: "IX_LEGAL_VERIFICATIONS_VerifierId",
                table: "LEGAL_VERIFICATIONS");

            migrationBuilder.DropIndex(
                name: "IX_HANDOVER_REQUESTS_ExecutorId",
                table: "HANDOVER_REQUESTS");

            migrationBuilder.DropIndex(
                name: "IX_HANDOVER_REQUESTS_VaultId",
                table: "HANDOVER_REQUESTS");

            migrationBuilder.DropIndex(
                name: "IX_HANDOVER_CASES_AssignmentId",
                table: "HANDOVER_CASES");

            migrationBuilder.DropIndex(
                name: "IX_EXECUTOR_ASSIGNMENTS_ExecutorId",
                table: "EXECUTOR_ASSIGNMENTS");

            migrationBuilder.DropIndex(
                name: "IX_EXECUTOR_ASSIGNMENTS_VaultId",
                table: "EXECUTOR_ASSIGNMENTS");

            migrationBuilder.DropIndex(
                name: "IX_CONVERSATIONS_RequestId",
                table: "CONVERSATIONS");

            migrationBuilder.RenameColumn(
                name: "HandoverId",
                table: "NOTIFICATIONS",
                newName: "RelatedEntityId");

            migrationBuilder.AddColumn<DateTime>(
                name: "LastReminderSentAt",
                table: "PROOF_OF_LIFE",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RelatedEntityType",
                table: "NOTIFICATIONS",
                type: "character varying(50)",
                unicode: false,
                maxLength: 50,
                nullable: true);

            migrationBuilder.Sql(
                "UPDATE \"NOTIFICATIONS\" SET \"RelatedEntityType\" = 'HandoverCase' WHERE \"RelatedEntityId\" IS NOT NULL AND \"RelatedEntityType\" IS NULL;");

            migrationBuilder.AlterColumn<string>(
                name: "Content",
                table: "MESSAGES",
                type: "character varying(4000)",
                maxLength: 4000,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AddColumn<int>(
                name: "HandoverDocumentId",
                table: "MESSAGES",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ReadAt",
                table: "MESSAGES",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "AssignedByUserId",
                table: "LEGAL_VERIFICATIONS",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AssignmentMethod",
                table: "LEGAL_VERIFICATIONS",
                type: "character varying(30)",
                unicode: false,
                maxLength: 30,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "CandidatePoolSize",
                table: "LEGAL_VERIFICATIONS",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Round",
                table: "LEGAL_VERIFICATIONS",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "SubmissionNote",
                table: "LEGAL_VERIFICATIONS",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AlterColumn<int>(
                name: "ExecutorId",
                table: "HANDOVER_REQUESTS",
                type: "integer",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "integer");

            migrationBuilder.AddColumn<string>(
                name: "CancelReason",
                table: "HANDOVER_REQUESTS",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "CancelledAt",
                table: "HANDOVER_REQUESTS",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "CancelledByUserId",
                table: "HANDOVER_REQUESTS",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CaseNumber",
                table: "HANDOVER_REQUESTS",
                type: "character varying(32)",
                unicode: false,
                maxLength: 32,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "DeclineReason",
                table: "HANDOVER_REQUESTS",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "DeclinedAt",
                table: "HANDOVER_REQUESTS",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ExecutorAcceptDeadline",
                table: "HANDOVER_REQUESTS",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "OpenedByUserId",
                table: "HANDOVER_REQUESTS",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ReleasedAt",
                table: "HANDOVER_REQUESTS",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "FirstAccessedAt",
                table: "HANDOVER_CASES",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "GrantedAt",
                table: "HANDOVER_CASES",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ReceivedAt",
                table: "HANDOVER_CASES",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "RevokedAt",
                table: "HANDOVER_CASES",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RevokedReason",
                table: "HANDOVER_CASES",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "AcceptDeadline",
                table: "EXECUTOR_ASSIGNMENTS",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Algorithm",
                table: "DIGITAL_SIGNATURES",
                type: "character varying(30)",
                unicode: false,
                maxLength: 30,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "SignedContentHash",
                table: "DIGITAL_SIGNATURES",
                type: "character(64)",
                unicode: false,
                fixedLength: true,
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "SignedPayload",
                table: "DIGITAL_SIGNATURES",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "SigningKeyId",
                table: "DIGITAL_SIGNATURES",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "HANDOVER_STATUS_HISTORY",
                columns: table => new
                {
                    HistoryId = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    RequestId = table.Column<int>(type: "integer", nullable: false),
                    FromStatus = table.Column<string>(type: "character varying(20)", unicode: false, maxLength: 20, nullable: true),
                    ToStatus = table.Column<string>(type: "character varying(20)", unicode: false, maxLength: 20, nullable: false),
                    Action = table.Column<string>(type: "character varying(50)", unicode: false, maxLength: 50, nullable: false),
                    ActorUserId = table.Column<int>(type: "integer", nullable: true),
                    ActorRole = table.Column<string>(type: "character varying(50)", unicode: false, maxLength: 50, nullable: true),
                    Reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    OccurredAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HANDOVER_STATUS_HISTORY", x => x.HistoryId);
                    table.CheckConstraint("CK_HANDOVER_STATUS_HISTORY_FromStatus", "\"FromStatus\" IN ('Pending_Executor', 'Draft', 'Pending_Legal', 'Additional_Info', 'Approved', 'In_Progress', 'Completed', 'Rejected', 'Declined', 'Cancelled')");
                    table.CheckConstraint("CK_HANDOVER_STATUS_HISTORY_ToStatus", "\"ToStatus\" IN ('Pending_Executor', 'Draft', 'Pending_Legal', 'Additional_Info', 'Approved', 'In_Progress', 'Completed', 'Rejected', 'Declined', 'Cancelled')");
                    table.ForeignKey(
                        name: "FK_HandoverHist_ActorUsers",
                        column: x => x.ActorUserId,
                        principalTable: "USERS",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_HandoverHist_Requests",
                        column: x => x.RequestId,
                        principalTable: "HANDOVER_REQUESTS",
                        principalColumn: "RequestId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SIGNING_KEYS",
                columns: table => new
                {
                    SigningKeyId = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    UserId = table.Column<int>(type: "integer", nullable: false),
                    KeyVersion = table.Column<int>(type: "integer", nullable: false),
                    Algorithm = table.Column<string>(type: "character varying(30)", unicode: false, maxLength: 30, nullable: false),
                    PublicKeyPem = table.Column<string>(type: "character varying(4000)", unicode: false, maxLength: 4000, nullable: false),
                    PublicKeyFingerprint = table.Column<string>(type: "character(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: false),
                    PrivateKeyEncrypted = table.Column<byte[]>(type: "bytea", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", unicode: false, maxLength: 20, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ExpiresAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RevokedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ConcurrencyStamp = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SIGNING_KEYS", x => x.SigningKeyId);
                    table.CheckConstraint("CK_SIGNING_KEYS_Algorithm", "\"Algorithm\" IN ('EcdsaP256Sha256', 'RsaPssSha256')");
                    table.CheckConstraint("CK_SIGNING_KEYS_KeyVersion", "\"KeyVersion\" >= 1");
                    table.CheckConstraint("CK_SIGNING_KEYS_Status", "\"Status\" IN ('Active', 'Rotated', 'Revoked')");
                    table.ForeignKey(
                        name: "FK_SigningKeys_Users",
                        column: x => x.UserId,
                        principalTable: "USERS",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PROOF_OF_LIFE_Status_NextPingDue",
                table: "PROOF_OF_LIFE",
                columns: new[] { "Status", "NextPingDue" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_OTP_CHALLENGES_Purpose",
                table: "OTP_CHALLENGES",
                sql: "\"Purpose\" IN ('EmailVerification', 'LoginTwoFactor', 'PasswordReset', 'BeneficiaryStepUp', 'AssetSecretStepUp', 'TwoFactorSetup', 'TwoFactorDisable', 'SetPassword', 'OwnerHaltStepUp')");

            migrationBuilder.CreateIndex(
                name: "IX_NOTIFICATIONS_UserId_IsRead_CreatedAt",
                table: "NOTIFICATIONS",
                columns: new[] { "UserId", "IsRead", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_MESSAGES_ConversationId_SentAt",
                table: "MESSAGES",
                columns: new[] { "ConversationId", "SentAt" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "IX_MESSAGES_HandoverDocumentId",
                table: "MESSAGES",
                column: "HandoverDocumentId",
                filter: "\"HandoverDocumentId\" IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_MESSAGES_ContentOrDocument",
                table: "MESSAGES",
                sql: "(\"Content\" IS NOT NULL OR \"HandoverDocumentId\" IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_MESSAGES_MessageType",
                table: "MESSAGES",
                sql: "\"MessageType\" IN ('Text', 'Attachment', 'TextWithAttachment')");

            migrationBuilder.CreateIndex(
                name: "IX_LEGAL_VERIFICATIONS_AssignedByUserId",
                table: "LEGAL_VERIFICATIONS",
                column: "AssignedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_LEGAL_VERIFICATIONS_VerifierId_Status",
                table: "LEGAL_VERIFICATIONS",
                columns: new[] { "VerifierId", "Status" });

            migrationBuilder.CreateIndex(
                name: "UQ_LEGAL_VERIFICATIONS_RequestId_Pending",
                table: "LEGAL_VERIFICATIONS",
                column: "RequestId",
                unique: true,
                filter: "\"Status\" = 'Pending'");

            migrationBuilder.CreateIndex(
                name: "UQ_LEGAL_VERIFICATIONS_RequestId_Round",
                table: "LEGAL_VERIFICATIONS",
                columns: new[] { "RequestId", "Round" },
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_LEGAL_VERIFICATIONS_AssignmentMethod",
                table: "LEGAL_VERIFICATIONS",
                sql: "\"AssignmentMethod\" IN ('SystemRandom', 'PreviousRoundRetained', 'AdminReassigned')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_LEGAL_VERIFICATIONS_CandidatePoolSize",
                table: "LEGAL_VERIFICATIONS",
                sql: "((\"AssignmentMethod\" = 'SystemRandom') AND (\"CandidatePoolSize\" IS NOT NULL) AND (\"CandidatePoolSize\" >= 1) OR (\"AssignmentMethod\" <> 'SystemRandom') AND (\"CandidatePoolSize\" IS NULL))");

            migrationBuilder.AddCheckConstraint(
                name: "CK_LEGAL_VERIFICATIONS_Round",
                table: "LEGAL_VERIFICATIONS",
                sql: "\"Round\" >= 1");

            migrationBuilder.CreateIndex(
                name: "IX_HANDOVER_REQUESTS_CancelledByUserId",
                table: "HANDOVER_REQUESTS",
                column: "CancelledByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_HANDOVER_REQUESTS_ExecutorId_Status",
                table: "HANDOVER_REQUESTS",
                columns: new[] { "ExecutorId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_HANDOVER_REQUESTS_OpenedByUserId",
                table: "HANDOVER_REQUESTS",
                column: "OpenedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_HANDOVER_REQUESTS_Status_AcceptDeadline",
                table: "HANDOVER_REQUESTS",
                columns: new[] { "Status", "ExecutorAcceptDeadline" });

            migrationBuilder.CreateIndex(
                name: "IX_HANDOVER_REQUESTS_VaultId_Status",
                table: "HANDOVER_REQUESTS",
                columns: new[] { "VaultId", "Status" });

            migrationBuilder.CreateIndex(
                name: "UQ_HANDOVER_REQUESTS_CaseNumber",
                table: "HANDOVER_REQUESTS",
                column: "CaseNumber",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_HANDOVER_DOCUMENTS_Request_Type_Status",
                table: "HANDOVER_DOCUMENTS",
                columns: new[] { "RequestId", "DocumentType", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_HANDOVER_CASES_AssignmentId_Status",
                table: "HANDOVER_CASES",
                columns: new[] { "AssignmentId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_EXECUTOR_ASSIGNMENTS_ExecutorId_Status",
                table: "EXECUTOR_ASSIGNMENTS",
                columns: new[] { "ExecutorId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_EXECUTOR_ASSIGNMENTS_Status_AcceptDeadline",
                table: "EXECUTOR_ASSIGNMENTS",
                columns: new[] { "Status", "AcceptDeadline" });

            migrationBuilder.CreateIndex(
                name: "IX_EXECUTOR_ASSIGNMENTS_VaultId_ExecutorId",
                table: "EXECUTOR_ASSIGNMENTS",
                columns: new[] { "VaultId", "ExecutorId" });

            migrationBuilder.CreateIndex(
                name: "IX_DIGITAL_SIGNATURES_SigningKeyId",
                table: "DIGITAL_SIGNATURES",
                column: "SigningKeyId");

            migrationBuilder.CreateIndex(
                name: "UQ_DIGITAL_SIGNATURES_VerificationId_Valid",
                table: "DIGITAL_SIGNATURES",
                column: "VerificationId",
                unique: true,
                filter: "\"Status\" = 'Valid'");

            migrationBuilder.AddCheckConstraint(
                name: "CK_DIGITAL_SIGNATURES_Algorithm",
                table: "DIGITAL_SIGNATURES",
                sql: "\"Algorithm\" IN ('EcdsaP256Sha256', 'RsaPssSha256')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_DIGITAL_SIGNATURES_Status",
                table: "DIGITAL_SIGNATURES",
                sql: "\"Status\" IN ('Valid', 'Revoked')");

            migrationBuilder.CreateIndex(
                name: "UQ_CONVERSATIONS_RequestId",
                table: "CONVERSATIONS",
                column: "RequestId",
                unique: true,
                filter: "\"RequestId\" IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_CONVERSATIONS_Type",
                table: "CONVERSATIONS",
                sql: "\"Type\" IN ('HandoverReview')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_BENEFICIARY_RECEIPTS_Status",
                table: "BENEFICIARY_RECEIPTS",
                sql: "\"Status\" IN ('Confirmed')");

            migrationBuilder.CreateIndex(
                name: "IX_HANDOVER_STATUS_HISTORY_ActorUserId",
                table: "HANDOVER_STATUS_HISTORY",
                column: "ActorUserId");

            migrationBuilder.CreateIndex(
                name: "IX_HANDOVER_STATUS_HISTORY_RequestId_OccurredAt",
                table: "HANDOVER_STATUS_HISTORY",
                columns: new[] { "RequestId", "OccurredAt" });

            migrationBuilder.CreateIndex(
                name: "UQ_SIGNING_KEYS_PublicKeyFingerprint",
                table: "SIGNING_KEYS",
                column: "PublicKeyFingerprint",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UQ_SIGNING_KEYS_UserId_Active",
                table: "SIGNING_KEYS",
                column: "UserId",
                unique: true,
                filter: "\"Status\" = 'Active'");

            migrationBuilder.CreateIndex(
                name: "UQ_SIGNING_KEYS_UserId_KeyVersion",
                table: "SIGNING_KEYS",
                columns: new[] { "UserId", "KeyVersion" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_Signatures_SigningKeys",
                table: "DIGITAL_SIGNATURES",
                column: "SigningKeyId",
                principalTable: "SIGNING_KEYS",
                principalColumn: "SigningKeyId",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_HandoverReq_CancelledBy",
                table: "HANDOVER_REQUESTS",
                column: "CancelledByUserId",
                principalTable: "USERS",
                principalColumn: "UserId",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_HandoverReq_OpenedBy",
                table: "HANDOVER_REQUESTS",
                column: "OpenedByUserId",
                principalTable: "USERS",
                principalColumn: "UserId",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_LegalVerif_AssignedBy",
                table: "LEGAL_VERIFICATIONS",
                column: "AssignedByUserId",
                principalTable: "USERS",
                principalColumn: "UserId",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Messages_HandoverDocuments",
                table: "MESSAGES",
                column: "HandoverDocumentId",
                principalTable: "HANDOVER_DOCUMENTS",
                principalColumn: "HandoverDocumentId",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Signatures_SigningKeys",
                table: "DIGITAL_SIGNATURES");

            migrationBuilder.DropForeignKey(
                name: "FK_HandoverReq_CancelledBy",
                table: "HANDOVER_REQUESTS");

            migrationBuilder.DropForeignKey(
                name: "FK_HandoverReq_OpenedBy",
                table: "HANDOVER_REQUESTS");

            migrationBuilder.DropForeignKey(
                name: "FK_LegalVerif_AssignedBy",
                table: "LEGAL_VERIFICATIONS");

            migrationBuilder.DropForeignKey(
                name: "FK_Messages_HandoverDocuments",
                table: "MESSAGES");

            migrationBuilder.DropTable(
                name: "HANDOVER_STATUS_HISTORY");

            migrationBuilder.DropTable(
                name: "SIGNING_KEYS");

            migrationBuilder.DropIndex(
                name: "IX_PROOF_OF_LIFE_Status_NextPingDue",
                table: "PROOF_OF_LIFE");

            migrationBuilder.DropCheckConstraint(
                name: "CK_OTP_CHALLENGES_Purpose",
                table: "OTP_CHALLENGES");

            migrationBuilder.DropIndex(
                name: "IX_NOTIFICATIONS_UserId_IsRead_CreatedAt",
                table: "NOTIFICATIONS");

            migrationBuilder.DropIndex(
                name: "IX_MESSAGES_ConversationId_SentAt",
                table: "MESSAGES");

            migrationBuilder.DropIndex(
                name: "IX_MESSAGES_HandoverDocumentId",
                table: "MESSAGES");

            migrationBuilder.DropCheckConstraint(
                name: "CK_MESSAGES_ContentOrDocument",
                table: "MESSAGES");

            migrationBuilder.DropCheckConstraint(
                name: "CK_MESSAGES_MessageType",
                table: "MESSAGES");

            migrationBuilder.DropIndex(
                name: "IX_LEGAL_VERIFICATIONS_AssignedByUserId",
                table: "LEGAL_VERIFICATIONS");

            migrationBuilder.DropIndex(
                name: "IX_LEGAL_VERIFICATIONS_VerifierId_Status",
                table: "LEGAL_VERIFICATIONS");

            migrationBuilder.DropIndex(
                name: "UQ_LEGAL_VERIFICATIONS_RequestId_Pending",
                table: "LEGAL_VERIFICATIONS");

            migrationBuilder.DropIndex(
                name: "UQ_LEGAL_VERIFICATIONS_RequestId_Round",
                table: "LEGAL_VERIFICATIONS");

            migrationBuilder.DropCheckConstraint(
                name: "CK_LEGAL_VERIFICATIONS_AssignmentMethod",
                table: "LEGAL_VERIFICATIONS");

            migrationBuilder.DropCheckConstraint(
                name: "CK_LEGAL_VERIFICATIONS_CandidatePoolSize",
                table: "LEGAL_VERIFICATIONS");

            migrationBuilder.DropCheckConstraint(
                name: "CK_LEGAL_VERIFICATIONS_Round",
                table: "LEGAL_VERIFICATIONS");

            migrationBuilder.DropIndex(
                name: "IX_HANDOVER_REQUESTS_CancelledByUserId",
                table: "HANDOVER_REQUESTS");

            migrationBuilder.DropIndex(
                name: "IX_HANDOVER_REQUESTS_ExecutorId_Status",
                table: "HANDOVER_REQUESTS");

            migrationBuilder.DropIndex(
                name: "IX_HANDOVER_REQUESTS_OpenedByUserId",
                table: "HANDOVER_REQUESTS");

            migrationBuilder.DropIndex(
                name: "IX_HANDOVER_REQUESTS_Status_AcceptDeadline",
                table: "HANDOVER_REQUESTS");

            migrationBuilder.DropIndex(
                name: "IX_HANDOVER_REQUESTS_VaultId_Status",
                table: "HANDOVER_REQUESTS");

            migrationBuilder.DropIndex(
                name: "UQ_HANDOVER_REQUESTS_CaseNumber",
                table: "HANDOVER_REQUESTS");

            migrationBuilder.DropIndex(
                name: "IX_HANDOVER_DOCUMENTS_Request_Type_Status",
                table: "HANDOVER_DOCUMENTS");

            migrationBuilder.DropIndex(
                name: "IX_HANDOVER_CASES_AssignmentId_Status",
                table: "HANDOVER_CASES");

            migrationBuilder.DropIndex(
                name: "IX_EXECUTOR_ASSIGNMENTS_ExecutorId_Status",
                table: "EXECUTOR_ASSIGNMENTS");

            migrationBuilder.DropIndex(
                name: "IX_EXECUTOR_ASSIGNMENTS_Status_AcceptDeadline",
                table: "EXECUTOR_ASSIGNMENTS");

            migrationBuilder.DropIndex(
                name: "IX_EXECUTOR_ASSIGNMENTS_VaultId_ExecutorId",
                table: "EXECUTOR_ASSIGNMENTS");

            migrationBuilder.DropIndex(
                name: "IX_DIGITAL_SIGNATURES_SigningKeyId",
                table: "DIGITAL_SIGNATURES");

            migrationBuilder.DropIndex(
                name: "UQ_DIGITAL_SIGNATURES_VerificationId_Valid",
                table: "DIGITAL_SIGNATURES");

            migrationBuilder.DropCheckConstraint(
                name: "CK_DIGITAL_SIGNATURES_Algorithm",
                table: "DIGITAL_SIGNATURES");

            migrationBuilder.DropCheckConstraint(
                name: "CK_DIGITAL_SIGNATURES_Status",
                table: "DIGITAL_SIGNATURES");

            migrationBuilder.DropIndex(
                name: "UQ_CONVERSATIONS_RequestId",
                table: "CONVERSATIONS");

            migrationBuilder.DropCheckConstraint(
                name: "CK_CONVERSATIONS_Type",
                table: "CONVERSATIONS");

            migrationBuilder.DropCheckConstraint(
                name: "CK_BENEFICIARY_RECEIPTS_Status",
                table: "BENEFICIARY_RECEIPTS");

            migrationBuilder.DropColumn(
                name: "LastReminderSentAt",
                table: "PROOF_OF_LIFE");

            migrationBuilder.DropColumn(
                name: "RelatedEntityType",
                table: "NOTIFICATIONS");

            migrationBuilder.DropColumn(
                name: "HandoverDocumentId",
                table: "MESSAGES");

            migrationBuilder.DropColumn(
                name: "ReadAt",
                table: "MESSAGES");

            migrationBuilder.DropColumn(
                name: "AssignedByUserId",
                table: "LEGAL_VERIFICATIONS");

            migrationBuilder.DropColumn(
                name: "AssignmentMethod",
                table: "LEGAL_VERIFICATIONS");

            migrationBuilder.DropColumn(
                name: "CandidatePoolSize",
                table: "LEGAL_VERIFICATIONS");

            migrationBuilder.DropColumn(
                name: "Round",
                table: "LEGAL_VERIFICATIONS");

            migrationBuilder.DropColumn(
                name: "SubmissionNote",
                table: "LEGAL_VERIFICATIONS");

            migrationBuilder.DropColumn(
                name: "CancelReason",
                table: "HANDOVER_REQUESTS");

            migrationBuilder.DropColumn(
                name: "CancelledAt",
                table: "HANDOVER_REQUESTS");

            migrationBuilder.DropColumn(
                name: "CancelledByUserId",
                table: "HANDOVER_REQUESTS");

            migrationBuilder.DropColumn(
                name: "CaseNumber",
                table: "HANDOVER_REQUESTS");

            migrationBuilder.DropColumn(
                name: "DeclineReason",
                table: "HANDOVER_REQUESTS");

            migrationBuilder.DropColumn(
                name: "DeclinedAt",
                table: "HANDOVER_REQUESTS");

            migrationBuilder.DropColumn(
                name: "ExecutorAcceptDeadline",
                table: "HANDOVER_REQUESTS");

            migrationBuilder.DropColumn(
                name: "OpenedByUserId",
                table: "HANDOVER_REQUESTS");

            migrationBuilder.DropColumn(
                name: "ReleasedAt",
                table: "HANDOVER_REQUESTS");

            migrationBuilder.DropColumn(
                name: "FirstAccessedAt",
                table: "HANDOVER_CASES");

            migrationBuilder.DropColumn(
                name: "GrantedAt",
                table: "HANDOVER_CASES");

            migrationBuilder.DropColumn(
                name: "ReceivedAt",
                table: "HANDOVER_CASES");

            migrationBuilder.DropColumn(
                name: "RevokedAt",
                table: "HANDOVER_CASES");

            migrationBuilder.DropColumn(
                name: "RevokedReason",
                table: "HANDOVER_CASES");

            migrationBuilder.DropColumn(
                name: "AcceptDeadline",
                table: "EXECUTOR_ASSIGNMENTS");

            migrationBuilder.DropColumn(
                name: "Algorithm",
                table: "DIGITAL_SIGNATURES");

            migrationBuilder.DropColumn(
                name: "SignedContentHash",
                table: "DIGITAL_SIGNATURES");

            migrationBuilder.DropColumn(
                name: "SignedPayload",
                table: "DIGITAL_SIGNATURES");

            migrationBuilder.DropColumn(
                name: "SigningKeyId",
                table: "DIGITAL_SIGNATURES");

            migrationBuilder.Sql(
                "UPDATE \"NOTIFICATIONS\" SET \"RelatedEntityId\" = NULL WHERE \"RelatedEntityType\" IS NOT NULL AND \"RelatedEntityType\" <> 'HandoverCase';");

            migrationBuilder.RenameColumn(
                name: "RelatedEntityId",
                table: "NOTIFICATIONS",
                newName: "HandoverId");

            migrationBuilder.AlterColumn<string>(
                name: "Content",
                table: "MESSAGES",
                type: "text",
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "character varying(4000)",
                oldMaxLength: 4000,
                oldNullable: true);

            migrationBuilder.AlterColumn<int>(
                name: "ExecutorId",
                table: "HANDOVER_REQUESTS",
                type: "integer",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "integer",
                oldNullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_OTP_CHALLENGES_Purpose",
                table: "OTP_CHALLENGES",
                sql: "\"Purpose\" IN ('EmailVerification', 'LoginTwoFactor', 'PasswordReset', 'BeneficiaryStepUp', 'AssetSecretStepUp', 'TwoFactorSetup', 'TwoFactorDisable', 'SetPassword')");

            migrationBuilder.CreateIndex(
                name: "IX_NOTIFICATIONS_HandoverId",
                table: "NOTIFICATIONS",
                column: "HandoverId");

            migrationBuilder.CreateIndex(
                name: "IX_NOTIFICATIONS_UserId",
                table: "NOTIFICATIONS",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_MESSAGES_ConversationId",
                table: "MESSAGES",
                column: "ConversationId");

            migrationBuilder.CreateIndex(
                name: "IX_LEGAL_VERIFICATIONS_VerifierId",
                table: "LEGAL_VERIFICATIONS",
                column: "VerifierId");

            migrationBuilder.CreateIndex(
                name: "IX_HANDOVER_REQUESTS_ExecutorId",
                table: "HANDOVER_REQUESTS",
                column: "ExecutorId");

            migrationBuilder.CreateIndex(
                name: "IX_HANDOVER_REQUESTS_VaultId",
                table: "HANDOVER_REQUESTS",
                column: "VaultId");

            migrationBuilder.CreateIndex(
                name: "IX_HANDOVER_CASES_AssignmentId",
                table: "HANDOVER_CASES",
                column: "AssignmentId");

            migrationBuilder.CreateIndex(
                name: "IX_EXECUTOR_ASSIGNMENTS_ExecutorId",
                table: "EXECUTOR_ASSIGNMENTS",
                column: "ExecutorId");

            migrationBuilder.CreateIndex(
                name: "IX_EXECUTOR_ASSIGNMENTS_VaultId",
                table: "EXECUTOR_ASSIGNMENTS",
                column: "VaultId");

            migrationBuilder.CreateIndex(
                name: "IX_CONVERSATIONS_RequestId",
                table: "CONVERSATIONS",
                column: "RequestId");

            migrationBuilder.AddForeignKey(
                name: "FK_Notif_HandoverCases",
                table: "NOTIFICATIONS",
                column: "HandoverId",
                principalTable: "HANDOVER_CASES",
                principalColumn: "HandoverId",
                onDelete: ReferentialAction.Restrict);
        }
    }
}
