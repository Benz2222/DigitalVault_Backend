using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace DigitalVault.DAL.Migrations
{
    /// <inheritdoc />
    public partial class AddInvitations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "INVITATIONS",
                columns: table => new
                {
                    InvitationId = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    VaultId = table.Column<int>(type: "integer", nullable: false),
                    Email = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    InvitationType = table.Column<string>(type: "character varying(20)", unicode: false, maxLength: 20, nullable: false),
                    TokenHash = table.Column<string>(type: "character varying(64)", unicode: false, maxLength: 64, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", unicode: false, maxLength: 20, nullable: false),
                    InvitedByUserId = table.Column<int>(type: "integer", nullable: false),
                    RespondedByUserId = table.Column<int>(type: "integer", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ExpiresAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    RespondedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ConcurrencyStamp = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_INVITATIONS", x => x.InvitationId);
                    table.CheckConstraint("CK_INVITATIONS_InvitationType", "\"InvitationType\" IN ('Executor', 'Beneficiary')");
                    table.CheckConstraint("CK_INVITATIONS_Status", "\"Status\" IN ('Pending', 'Accepted', 'Declined', 'Revoked', 'Expired')");
                    table.ForeignKey(
                        name: "FK_Invitations_InvitedBy",
                        column: x => x.InvitedByUserId,
                        principalTable: "USERS",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Invitations_RespondedBy",
                        column: x => x.RespondedByUserId,
                        principalTable: "USERS",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Invitations_Vaults",
                        column: x => x.VaultId,
                        principalTable: "DIGITAL_VAULTS",
                        principalColumn: "VaultId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_INVITATIONS_Email",
                table: "INVITATIONS",
                column: "Email");

            migrationBuilder.CreateIndex(
                name: "IX_INVITATIONS_InvitedByUserId",
                table: "INVITATIONS",
                column: "InvitedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_INVITATIONS_RespondedByUserId",
                table: "INVITATIONS",
                column: "RespondedByUserId");

            migrationBuilder.CreateIndex(
                name: "UQ_INVITATIONS_TokenHash",
                table: "INVITATIONS",
                column: "TokenHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UQ_INVITATIONS_VaultId_Type_Pending",
                table: "INVITATIONS",
                columns: new[] { "VaultId", "InvitationType" },
                unique: true,
                filter: "\"Status\" = 'Pending'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "INVITATIONS");
        }
    }
}
