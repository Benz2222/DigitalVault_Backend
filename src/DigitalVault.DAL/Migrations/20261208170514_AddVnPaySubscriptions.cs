using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace DigitalVault.DAL.Migrations
{
    /// <inheritdoc />
    public partial class AddVnPaySubscriptions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ConcurrencyStamp",
                table: "USER_SUBSCRIPTIONS",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<Guid>(
                name: "ConcurrencyStamp",
                table: "PAYMENT_TRANSACTIONS",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<DateTime>(
                name: "ExpiresAt",
                table: "PAYMENT_TRANSACTIONS",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "PaidAt",
                table: "PAYMENT_TRANSACTIONS",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PlanId",
                table: "PAYMENT_TRANSACTIONS",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProviderResponseCode",
                table: "PAYMENT_TRANSACTIONS",
                type: "character varying(10)",
                unicode: false,
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProviderTransactionNo",
                table: "PAYMENT_TRANSACTIONS",
                type: "character varying(50)",
                unicode: false,
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "UpdatedAt",
                table: "PAYMENT_TRANSACTIONS",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.InsertData(
                table: "SUBSCRIPTION_PLANS",
                columns: new[] { "PlanId", "CreatedAt", "DurationDays", "IsActive", "MaxStorageBytes", "MaxVaults", "PlanName", "Price" },
                values: new object[,]
                {
                    { 1, new DateTime(2026, 12, 1, 0, 0, 0, 0, DateTimeKind.Utc), 0, true, 52428800L, 1, "Free", 0m },
                    { 2, new DateTime(2026, 12, 1, 0, 0, 0, 0, DateTimeKind.Utc), 30, true, 2147483648L, 10, "Premium", 99000m }
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_USER_SUBSCRIPTIONS_Status",
                table: "USER_SUBSCRIPTIONS",
                sql: "\"Status\" IN ('Active', 'Expired')");

            migrationBuilder.CreateIndex(
                name: "UQ_SUBSCRIPTION_PLANS_PlanName",
                table: "SUBSCRIPTION_PLANS",
                column: "PlanName",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PAYMENT_TRANSACTIONS_PlanId",
                table: "PAYMENT_TRANSACTIONS",
                column: "PlanId");

            migrationBuilder.CreateIndex(
                name: "UQ_PAYMENT_TRANSACTIONS_Method_Code",
                table: "PAYMENT_TRANSACTIONS",
                columns: new[] { "PaymentMethod", "TransactionCode" },
                unique: true,
                filter: "\"TransactionCode\" IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PAYMENT_TRANSACTIONS_Status",
                table: "PAYMENT_TRANSACTIONS",
                sql: "\"Status\" IN ('Pending', 'Success', 'Failed')");

            migrationBuilder.AddForeignKey(
                name: "FK_PayTrans_Plans",
                table: "PAYMENT_TRANSACTIONS",
                column: "PlanId",
                principalTable: "SUBSCRIPTION_PLANS",
                principalColumn: "PlanId",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_PayTrans_Plans",
                table: "PAYMENT_TRANSACTIONS");

            migrationBuilder.DropCheckConstraint(
                name: "CK_USER_SUBSCRIPTIONS_Status",
                table: "USER_SUBSCRIPTIONS");

            migrationBuilder.DropIndex(
                name: "UQ_SUBSCRIPTION_PLANS_PlanName",
                table: "SUBSCRIPTION_PLANS");

            migrationBuilder.DropIndex(
                name: "IX_PAYMENT_TRANSACTIONS_PlanId",
                table: "PAYMENT_TRANSACTIONS");

            migrationBuilder.DropIndex(
                name: "UQ_PAYMENT_TRANSACTIONS_Method_Code",
                table: "PAYMENT_TRANSACTIONS");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PAYMENT_TRANSACTIONS_Status",
                table: "PAYMENT_TRANSACTIONS");

            migrationBuilder.DeleteData(
                table: "SUBSCRIPTION_PLANS",
                keyColumn: "PlanId",
                keyValue: 1);

            migrationBuilder.DeleteData(
                table: "SUBSCRIPTION_PLANS",
                keyColumn: "PlanId",
                keyValue: 2);

            migrationBuilder.DropColumn(
                name: "ConcurrencyStamp",
                table: "USER_SUBSCRIPTIONS");

            migrationBuilder.DropColumn(
                name: "ConcurrencyStamp",
                table: "PAYMENT_TRANSACTIONS");

            migrationBuilder.DropColumn(
                name: "ExpiresAt",
                table: "PAYMENT_TRANSACTIONS");

            migrationBuilder.DropColumn(
                name: "PaidAt",
                table: "PAYMENT_TRANSACTIONS");

            migrationBuilder.DropColumn(
                name: "PlanId",
                table: "PAYMENT_TRANSACTIONS");

            migrationBuilder.DropColumn(
                name: "ProviderResponseCode",
                table: "PAYMENT_TRANSACTIONS");

            migrationBuilder.DropColumn(
                name: "ProviderTransactionNo",
                table: "PAYMENT_TRANSACTIONS");

            migrationBuilder.DropColumn(
                name: "UpdatedAt",
                table: "PAYMENT_TRANSACTIONS");
        }
    }
}
