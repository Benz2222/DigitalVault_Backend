using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace DigitalVault.DAL.Migrations
{
    /// <inheritdoc />
    public partial class AddTwoFactorSessionsAndExternalLogins : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_REFRESH_TOKENS_RevokedReason",
                table: "REFRESH_TOKENS");

            migrationBuilder.DropCheckConstraint(
                name: "CK_OTP_CHALLENGES_Purpose",
                table: "OTP_CHALLENGES");

            migrationBuilder.AddColumn<int>(
                name: "FailedCount",
                table: "TWO_FACTOR_AUTHS",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "LockedUntil",
                table: "TWO_FACTOR_AUTHS",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CreatedByIp",
                table: "REFRESH_TOKENS",
                type: "character varying(45)",
                unicode: false,
                maxLength: 45,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SecurityStamp",
                table: "REFRESH_TOKENS",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "UserAgent",
                table: "REFRESH_TOKENS",
                type: "character varying(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "EXTERNAL_LOGINS",
                columns: table => new
                {
                    ExternalLoginId = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    UserId = table.Column<int>(type: "integer", nullable: false),
                    Provider = table.Column<string>(type: "character varying(30)", unicode: false, maxLength: 30, nullable: false),
                    ProviderSubject = table.Column<string>(type: "character varying(255)", unicode: false, maxLength: 255, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EXTERNAL_LOGINS", x => x.ExternalLoginId);
                    table.ForeignKey(
                        name: "FK_ExternalLogins_Users",
                        column: x => x.UserId,
                        principalTable: "USERS",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "LOGIN_CHALLENGES",
                columns: table => new
                {
                    LoginChallengeId = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    UserId = table.Column<int>(type: "integer", nullable: false),
                    ChallengeHash = table.Column<string>(type: "character(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: false),
                    Method = table.Column<string>(type: "character varying(20)", unicode: false, maxLength: 20, nullable: false),
                    ExpiresAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    AttemptCount = table.Column<int>(type: "integer", nullable: false),
                    ConsumedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    SecurityStamp = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ConcurrencyStamp = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LOGIN_CHALLENGES", x => x.LoginChallengeId);
                    table.CheckConstraint("CK_LOGIN_CHALLENGES_AttemptCount", "\"AttemptCount\" >= 0");
                    table.CheckConstraint("CK_LOGIN_CHALLENGES_Method", "\"Method\" IN ('Email', 'Totp')");
                    table.ForeignKey(
                        name: "FK_LoginChallenges_Users",
                        column: x => x.UserId,
                        principalTable: "USERS",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "TWO_FACTOR_RECOVERY_CODES",
                columns: table => new
                {
                    TwoFactorRecoveryCodeId = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    UserId = table.Column<int>(type: "integer", nullable: false),
                    CodeHash = table.Column<string>(type: "character(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: false),
                    UsedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ConcurrencyStamp = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TWO_FACTOR_RECOVERY_CODES", x => x.TwoFactorRecoveryCodeId);
                    table.ForeignKey(
                        name: "FK_RecoveryCodes_Users",
                        column: x => x.UserId,
                        principalTable: "USERS",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "UQ_TWO_FACTOR_AUTHS_UserId_Enabled",
                table: "TWO_FACTOR_AUTHS",
                column: "UserId",
                unique: true,
                filter: "\"IsEnabled\" = true");

            migrationBuilder.AddCheckConstraint(
                name: "CK_TWO_FACTOR_AUTHS_FailedCount",
                table: "TWO_FACTOR_AUTHS",
                sql: "\"FailedCount\" >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_REFRESH_TOKENS_RevokedReason",
                table: "REFRESH_TOKENS",
                sql: "\"RevokedReason\" IN ('Rotated', 'Logout', 'ReuseDetected', 'PasswordChanged', 'AdminRevoked', 'PasswordReset', 'SessionRevoked', 'TwoFactorChanged')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_OTP_CHALLENGES_Purpose",
                table: "OTP_CHALLENGES",
                sql: "\"Purpose\" IN ('EmailVerification', 'LoginTwoFactor', 'PasswordReset', 'BeneficiaryStepUp', 'AssetSecretStepUp', 'TwoFactorSetup', 'TwoFactorDisable', 'SetPassword')");

            migrationBuilder.CreateIndex(
                name: "UQ_EXTERNAL_LOGINS_Provider_Subject",
                table: "EXTERNAL_LOGINS",
                columns: new[] { "Provider", "ProviderSubject" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UQ_EXTERNAL_LOGINS_UserId_Provider",
                table: "EXTERNAL_LOGINS",
                columns: new[] { "UserId", "Provider" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_LOGIN_CHALLENGES_UserId",
                table: "LOGIN_CHALLENGES",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "UQ_LOGIN_CHALLENGES_ChallengeHash",
                table: "LOGIN_CHALLENGES",
                column: "ChallengeHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UQ_TWO_FACTOR_RECOVERY_CODES_UserId_CodeHash",
                table: "TWO_FACTOR_RECOVERY_CODES",
                columns: new[] { "UserId", "CodeHash" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "EXTERNAL_LOGINS");

            migrationBuilder.DropTable(
                name: "LOGIN_CHALLENGES");

            migrationBuilder.DropTable(
                name: "TWO_FACTOR_RECOVERY_CODES");

            migrationBuilder.DropIndex(
                name: "UQ_TWO_FACTOR_AUTHS_UserId_Enabled",
                table: "TWO_FACTOR_AUTHS");

            migrationBuilder.DropCheckConstraint(
                name: "CK_TWO_FACTOR_AUTHS_FailedCount",
                table: "TWO_FACTOR_AUTHS");

            migrationBuilder.DropCheckConstraint(
                name: "CK_REFRESH_TOKENS_RevokedReason",
                table: "REFRESH_TOKENS");

            migrationBuilder.DropCheckConstraint(
                name: "CK_OTP_CHALLENGES_Purpose",
                table: "OTP_CHALLENGES");

            migrationBuilder.DropColumn(
                name: "FailedCount",
                table: "TWO_FACTOR_AUTHS");

            migrationBuilder.DropColumn(
                name: "LockedUntil",
                table: "TWO_FACTOR_AUTHS");

            migrationBuilder.DropColumn(
                name: "CreatedByIp",
                table: "REFRESH_TOKENS");

            migrationBuilder.DropColumn(
                name: "SecurityStamp",
                table: "REFRESH_TOKENS");

            migrationBuilder.DropColumn(
                name: "UserAgent",
                table: "REFRESH_TOKENS");

            migrationBuilder.AddCheckConstraint(
                name: "CK_REFRESH_TOKENS_RevokedReason",
                table: "REFRESH_TOKENS",
                sql: "\"RevokedReason\" IN ('Rotated', 'Logout', 'ReuseDetected', 'PasswordChanged', 'AdminRevoked')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_OTP_CHALLENGES_Purpose",
                table: "OTP_CHALLENGES",
                sql: "\"Purpose\" IN ('EmailVerification', 'LoginTwoFactor', 'PasswordReset', 'BeneficiaryStepUp', 'AssetSecretStepUp')");
        }
    }
}
