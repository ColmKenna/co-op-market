using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Exchanges.Data.Migrations;

/// <inheritdoc />
public partial class _20261229202412_AddPayouts : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "Payment_NextTransferAtUtc",
            schema: "exchanges",
            table: "Exchanges",
            type: "datetimeoffset",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Payment_TransferId",
            schema: "exchanges",
            table: "Exchanges",
            type: "nvarchar(255)",
            maxLength: 255,
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "Payment_TransferredAtUtc",
            schema: "exchanges",
            table: "Exchanges",
            type: "datetimeoffset",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "PayoutAccounts",
            schema: "exchanges",
            columns: table => new
            {
                MemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                AccountId = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false),
                CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                Status = table.Column<int>(type: "int", nullable: false),
                FailedPayoutId = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: true),
                FailedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                NextCheckAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                WatchUntilUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                MustClose = table.Column<bool>(type: "bit", nullable: false),
                Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PayoutAccounts", x => x.MemberId);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Exchanges_Payment_PaidAtUtc",
            schema: "exchanges",
            table: "Exchanges",
            column: "Payment_PaidAtUtc",
            filter: "[Payment_PaidAtUtc] IS NOT NULL AND [Payment_TransferId] IS NULL");

        migrationBuilder.CreateIndex(
            name: "IX_PayoutAccounts_AccountId",
            schema: "exchanges",
            table: "PayoutAccounts",
            column: "AccountId",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_PayoutAccounts_NextCheckAtUtc",
            schema: "exchanges",
            table: "PayoutAccounts",
            column: "NextCheckAtUtc",
            filter: "[NextCheckAtUtc] IS NOT NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "PayoutAccounts",
            schema: "exchanges");

        migrationBuilder.DropIndex(
            name: "IX_Exchanges_Payment_PaidAtUtc",
            schema: "exchanges",
            table: "Exchanges");

        migrationBuilder.DropColumn(
            name: "Payment_NextTransferAtUtc",
            schema: "exchanges",
            table: "Exchanges");

        migrationBuilder.DropColumn(
            name: "Payment_TransferId",
            schema: "exchanges",
            table: "Exchanges");

        migrationBuilder.DropColumn(
            name: "Payment_TransferredAtUtc",
            schema: "exchanges",
            table: "Exchanges");
    }
}
