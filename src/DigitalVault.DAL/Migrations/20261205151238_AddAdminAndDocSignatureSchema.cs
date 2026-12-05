using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace DigitalVault.DAL.Migrations
{
    /// <inheritdoc />
    public partial class AddAdminAndDocSignatureSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "LastVerifiedAlgorithm",
                table: "HANDOVER_DOCUMENTS",
                type: "character varying(50)",
                unicode: false,
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "LastVerifiedAt",
                table: "HANDOVER_DOCUMENTS",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LastVerifiedProvider",
                table: "HANDOVER_DOCUMENTS",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LastVerifiedSigner",
                table: "HANDOVER_DOCUMENTS",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "LastVerifiedValid",
                table: "HANDOVER_DOCUMENTS",
                type: "boolean",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "INTEGRATION_SETTINGS",
                columns: table => new
                {
                    Code = table.Column<string>(type: "character varying(40)", unicode: false, maxLength: 40, nullable: false),
                    DisplayName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Provider = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    IsEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    LastCheckedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastCheckStatus = table.Column<string>(type: "character varying(30)", unicode: false, maxLength: 30, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_INTEGRATION_SETTINGS", x => x.Code);
                });

            migrationBuilder.CreateTable(
                name: "PROFESSIONAL_PROFILES",
                columns: table => new
                {
                    UserId = table.Column<int>(type: "integer", nullable: false),
                    ProfessionType = table.Column<string>(type: "character varying(20)", unicode: false, maxLength: 20, nullable: false),
                    MaxActiveCases = table.Column<int>(type: "integer", nullable: false),
                    IsAcceptingCases = table.Column<bool>(type: "boolean", nullable: false),
                    LicenseNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Organization = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    VerifiedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    VerifiedBy = table.Column<int>(type: "integer", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PROFESSIONAL_PROFILES", x => x.UserId);
                    table.CheckConstraint("CK_PROFESSIONAL_PROFILES_MaxActiveCases", "\"MaxActiveCases\" >= 1");
                    table.CheckConstraint("CK_PROFESSIONAL_PROFILES_ProfessionType", "\"ProfessionType\" IN ('Executor', 'LegalVerifier')");
                    table.ForeignKey(
                        name: "FK_ProfProfiles_Users",
                        column: x => x.UserId,
                        principalTable: "USERS",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ProfProfiles_Verifier",
                        column: x => x.VerifiedBy,
                        principalTable: "USERS",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SECURITY_ALERTS",
                columns: table => new
                {
                    AlertId = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    RuleCode = table.Column<string>(type: "character varying(60)", unicode: false, maxLength: 60, nullable: false),
                    Severity = table.Column<string>(type: "character varying(20)", unicode: false, maxLength: 20, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", unicode: false, maxLength: 20, nullable: false),
                    UserId = table.Column<int>(type: "integer", nullable: true),
                    VaultId = table.Column<int>(type: "integer", nullable: true),
                    Details = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ResolvedBy = table.Column<int>(type: "integer", nullable: true),
                    ResolvedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ResolutionNote = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SECURITY_ALERTS", x => x.AlertId);
                    table.CheckConstraint("CK_SECURITY_ALERTS_Severity", "\"Severity\" IN ('Low', 'Medium', 'High', 'Critical')");
                    table.CheckConstraint("CK_SECURITY_ALERTS_Status", "\"Status\" IN ('Open', 'Resolved')");
                    table.ForeignKey(
                        name: "FK_SecAlerts_Resolvers",
                        column: x => x.ResolvedBy,
                        principalTable: "USERS",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SecAlerts_Users",
                        column: x => x.UserId,
                        principalTable: "USERS",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SecAlerts_Vaults",
                        column: x => x.VaultId,
                        principalTable: "DIGITAL_VAULTS",
                        principalColumn: "VaultId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SYSTEM_SETTINGS",
                columns: table => new
                {
                    Key = table.Column<string>(type: "character varying(100)", unicode: false, maxLength: 100, nullable: false),
                    Value = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    UpdatedBy = table.Column<int>(type: "integer", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SYSTEM_SETTINGS", x => x.Key);
                    table.ForeignKey(
                        name: "FK_SysSettings_Users",
                        column: x => x.UpdatedBy,
                        principalTable: "USERS",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PROFESSIONAL_PROFILES_VerifiedBy",
                table: "PROFESSIONAL_PROFILES",
                column: "VerifiedBy");

            migrationBuilder.CreateIndex(
                name: "IX_SECURITY_ALERTS_ResolvedBy",
                table: "SECURITY_ALERTS",
                column: "ResolvedBy");

            migrationBuilder.CreateIndex(
                name: "IX_SECURITY_ALERTS_Status_Severity",
                table: "SECURITY_ALERTS",
                columns: new[] { "Status", "Severity" });

            migrationBuilder.CreateIndex(
                name: "IX_SECURITY_ALERTS_UserId",
                table: "SECURITY_ALERTS",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_SECURITY_ALERTS_VaultId",
                table: "SECURITY_ALERTS",
                column: "VaultId");

            migrationBuilder.CreateIndex(
                name: "IX_SYSTEM_SETTINGS_UpdatedBy",
                table: "SYSTEM_SETTINGS",
                column: "UpdatedBy");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "INTEGRATION_SETTINGS");

            migrationBuilder.DropTable(
                name: "PROFESSIONAL_PROFILES");

            migrationBuilder.DropTable(
                name: "SECURITY_ALERTS");

            migrationBuilder.DropTable(
                name: "SYSTEM_SETTINGS");

            migrationBuilder.DropColumn(
                name: "LastVerifiedAlgorithm",
                table: "HANDOVER_DOCUMENTS");

            migrationBuilder.DropColumn(
                name: "LastVerifiedAt",
                table: "HANDOVER_DOCUMENTS");

            migrationBuilder.DropColumn(
                name: "LastVerifiedProvider",
                table: "HANDOVER_DOCUMENTS");

            migrationBuilder.DropColumn(
                name: "LastVerifiedSigner",
                table: "HANDOVER_DOCUMENTS");

            migrationBuilder.DropColumn(
                name: "LastVerifiedValid",
                table: "HANDOVER_DOCUMENTS");
        }
    }
}
