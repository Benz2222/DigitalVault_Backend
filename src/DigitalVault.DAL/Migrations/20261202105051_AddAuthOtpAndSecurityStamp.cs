using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace DigitalVault.DAL.Migrations
{
    /// <inheritdoc />
    public partial class AddAuthOtpAndSecurityStamp : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "SecurityStamp",
                table: "USERS",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            // Existing rows must not share the all-zero placeholder stamp: give each its own random one (PostgreSQL 13+).
            migrationBuilder.Sql("UPDATE \"USERS\" SET \"SecurityStamp\" = gen_random_uuid();");

            migrationBuilder.CreateTable(
                name: "OTP_CHALLENGES",
                columns: table => new
                {
                    OtpChallengeId = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    UserId = table.Column<int>(type: "integer", nullable: false),
                    Purpose = table.Column<string>(type: "character varying(30)", unicode: false, maxLength: 30, nullable: false),
                    CodeHash = table.Column<string>(type: "character(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: false),
                    ExpiresAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    AttemptCount = table.Column<int>(type: "integer", nullable: false),
                    ConsumedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ConcurrencyStamp = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OTP_CHALLENGES", x => x.OtpChallengeId);
                    table.CheckConstraint("CK_OTP_CHALLENGES_AttemptCount", "\"AttemptCount\" >= 0");
                    table.CheckConstraint("CK_OTP_CHALLENGES_Purpose", "\"Purpose\" IN ('EmailVerification', 'LoginTwoFactor', 'PasswordReset', 'BeneficiaryStepUp', 'AssetSecretStepUp')");
                    table.ForeignKey(
                        name: "FK_OtpChallenges_Users",
                        column: x => x.UserId,
                        principalTable: "USERS",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_OTP_CHALLENGES_UserId_Purpose",
                table: "OTP_CHALLENGES",
                columns: new[] { "UserId", "Purpose" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OTP_CHALLENGES");

            migrationBuilder.DropColumn(
                name: "SecurityStamp",
                table: "USERS");
        }
    }
}
