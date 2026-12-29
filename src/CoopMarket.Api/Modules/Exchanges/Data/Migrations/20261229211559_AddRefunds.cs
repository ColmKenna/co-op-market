using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Exchanges.Data.Migrations;

/// <inheritdoc />
public partial class _20261229211559_AddRefunds : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "Payment_RefundCents",
            schema: "exchanges",
            table: "Exchanges",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "Payment_TransferCents",
            schema: "exchanges",
            table: "Exchanges",
            type: "int",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "Refunds",
            schema: "exchanges",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ExchangeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Cents = table.Column<int>(type: "int", nullable: false),
                AskedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                StripeId = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: true),
                RefundedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                FailedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                IsShareGone = table.Column<bool>(type: "bit", nullable: false),
                SettledAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                SettledBy = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                NextStepAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Refunds", x => x.Id);
                table.ForeignKey(
                    name: "FK_Refunds_Exchanges_ExchangeId",
                    column: x => x.ExchangeId,
                    principalSchema: "exchanges",
                    principalTable: "Exchanges",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Refunds_ExchangeId",
            schema: "exchanges",
            table: "Refunds",
            column: "ExchangeId");

        migrationBuilder.CreateIndex(
            name: "IX_Refunds_FailedAtUtc",
            schema: "exchanges",
            table: "Refunds",
            column: "FailedAtUtc",
            filter: "[FailedAtUtc] IS NOT NULL AND [SettledAtUtc] IS NULL");

        migrationBuilder.CreateIndex(
            name: "IX_Refunds_NextStepAtUtc",
            schema: "exchanges",
            table: "Refunds",
            column: "NextStepAtUtc",
            filter: "[NextStepAtUtc] IS NOT NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "Refunds",
            schema: "exchanges");

        migrationBuilder.DropColumn(
            name: "Payment_RefundCents",
            schema: "exchanges",
            table: "Exchanges");

        migrationBuilder.DropColumn(
            name: "Payment_TransferCents",
            schema: "exchanges",
            table: "Exchanges");
    }
}
