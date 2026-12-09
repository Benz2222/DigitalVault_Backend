using System;
using DigitalVault.DAL.Context;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DigitalVault.DAL.Migrations
{
    /// <inheritdoc />
    public partial class AdminBilling : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_USER_SUBSCRIPTIONS_Status",
                table: "USER_SUBSCRIPTIONS");

            migrationBuilder.AddColumn<DateTime>(
                name: "CreatedAt",
                table: "USER_SUBSCRIPTIONS",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<string>(
                name: "Source",
                table: "USER_SUBSCRIPTIONS",
                type: "character varying(20)",
                unicode: false,
                maxLength: 20,
                nullable: false,
                defaultValue: "Payment");

            migrationBuilder.AddColumn<DateTime>(
                name: "UpdatedAt",
                table: "SUBSCRIPTION_PLANS",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<string>(
                name: "BankCode",
                table: "PAYMENT_TRANSACTIONS",
                type: "character varying(20)",
                unicode: false,
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ConfirmedBy",
                table: "PAYMENT_TRANSACTIONS",
                type: "character varying(20)",
                unicode: false,
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProviderTransactionStatus",
                table: "PAYMENT_TRANSACTIONS",
                type: "character varying(10)",
                unicode: false,
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Details",
                table: "AUDIT_LOGS",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            // Existing subscription rows were created when they started.
            migrationBuilder.Sql("UPDATE \"USER_SUBSCRIPTIONS\" SET \"CreatedAt\" = \"StartDate\"");

            // The two plans were seeded with explicit ids, which does not advance the identity sequence: a new plan would collide.
            var advanceIdentity = SqlDialect.For(migrationBuilder.ActiveProvider).AdvanceIdentityToMax("SUBSCRIPTION_PLANS", "PlanId");
            if (advanceIdentity is not null)
            {
                migrationBuilder.Sql(advanceIdentity);
            }

            // Plans inserted by hand have no real UpdatedAt (column default 0001-01-01): use their creation time.
            migrationBuilder.Sql("UPDATE \"SUBSCRIPTION_PLANS\" SET \"UpdatedAt\" = \"CreatedAt\" WHERE \"UpdatedAt\" < \"CreatedAt\"");

            migrationBuilder.UpdateData(
                table: "SUBSCRIPTION_PLANS",
                keyColumn: "PlanId",
                keyValue: 1,
                column: "UpdatedAt",
                value: new DateTime(2026, 12, 1, 0, 0, 0, 0, DateTimeKind.Utc));

            migrationBuilder.UpdateData(
                table: "SUBSCRIPTION_PLANS",
                keyColumn: "PlanId",
                keyValue: 2,
                column: "UpdatedAt",
                value: new DateTime(2026, 12, 1, 0, 0, 0, 0, DateTimeKind.Utc));

            migrationBuilder.AddCheckConstraint(
                name: "CK_USER_SUBSCRIPTIONS_Source",
                table: "USER_SUBSCRIPTIONS",
                sql: "\"Source\" IN ('Payment', 'AdminGrant')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_USER_SUBSCRIPTIONS_Status",
                table: "USER_SUBSCRIPTIONS",
                sql: "\"Status\" IN ('Active', 'Expired', 'Cancelled')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PAYMENT_TRANSACTIONS_ConfirmedBy",
                table: "PAYMENT_TRANSACTIONS",
                sql: "(\"ConfirmedBy\" IS NULL OR \"ConfirmedBy\" IN ('Ipn', 'Return', 'Admin'))");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("UPDATE \"USER_SUBSCRIPTIONS\" SET \"Status\" = 'Expired' WHERE \"Status\" = 'Cancelled'");

            migrationBuilder.DropCheckConstraint(
                name: "CK_USER_SUBSCRIPTIONS_Source",
                table: "USER_SUBSCRIPTIONS");

            migrationBuilder.DropCheckConstraint(
                name: "CK_USER_SUBSCRIPTIONS_Status",
                table: "USER_SUBSCRIPTIONS");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PAYMENT_TRANSACTIONS_ConfirmedBy",
                table: "PAYMENT_TRANSACTIONS");

            migrationBuilder.DropColumn(
                name: "CreatedAt",
                table: "USER_SUBSCRIPTIONS");

            migrationBuilder.DropColumn(
                name: "Source",
                table: "USER_SUBSCRIPTIONS");

            migrationBuilder.DropColumn(
                name: "UpdatedAt",
                table: "SUBSCRIPTION_PLANS");

            migrationBuilder.DropColumn(
                name: "BankCode",
                table: "PAYMENT_TRANSACTIONS");

            migrationBuilder.DropColumn(
                name: "ConfirmedBy",
                table: "PAYMENT_TRANSACTIONS");

            migrationBuilder.DropColumn(
                name: "ProviderTransactionStatus",
                table: "PAYMENT_TRANSACTIONS");

            migrationBuilder.DropColumn(
                name: "Details",
                table: "AUDIT_LOGS");

            migrationBuilder.AddCheckConstraint(
                name: "CK_USER_SUBSCRIPTIONS_Status",
                table: "USER_SUBSCRIPTIONS",
                sql: "\"Status\" IN ('Active', 'Expired')");
        }
    }
}
