using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Exchanges.Data.Migrations;

/// <inheritdoc />
public partial class _20261229191130_AddSharingPayments : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "AmountCents",
            schema: "exchanges",
            table: "Messages",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "Payment_GrossCents",
            schema: "exchanges",
            table: "Exchanges",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "Payment_NetCents",
            schema: "exchanges",
            table: "Exchanges",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "Payment_NextCheckAtUtc",
            schema: "exchanges",
            table: "Exchanges",
            type: "datetimeoffset",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "Payment_PaidAtUtc",
            schema: "exchanges",
            table: "Exchanges",
            type: "datetimeoffset",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "Payment_PlatformShareCents",
            schema: "exchanges",
            table: "Exchanges",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Payment_SessionId",
            schema: "exchanges",
            table: "Exchanges",
            type: "nvarchar(255)",
            maxLength: 255,
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_Exchanges_Payment_NextCheckAtUtc",
            schema: "exchanges",
            table: "Exchanges",
            column: "Payment_NextCheckAtUtc",
            filter: "[Payment_NextCheckAtUtc] IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_Exchanges_Payment_SessionId",
            schema: "exchanges",
            table: "Exchanges",
            column: "Payment_SessionId",
            unique: true,
            filter: "[Payment_SessionId] IS NOT NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Exchanges_Payment_NextCheckAtUtc",
            schema: "exchanges",
            table: "Exchanges");

        migrationBuilder.DropIndex(
            name: "IX_Exchanges_Payment_SessionId",
            schema: "exchanges",
            table: "Exchanges");

        migrationBuilder.DropColumn(
            name: "AmountCents",
            schema: "exchanges",
            table: "Messages");

        migrationBuilder.DropColumn(
            name: "Payment_GrossCents",
            schema: "exchanges",
            table: "Exchanges");

        migrationBuilder.DropColumn(
            name: "Payment_NetCents",
            schema: "exchanges",
            table: "Exchanges");

        migrationBuilder.DropColumn(
            name: "Payment_NextCheckAtUtc",
            schema: "exchanges",
            table: "Exchanges");

        migrationBuilder.DropColumn(
            name: "Payment_PaidAtUtc",
            schema: "exchanges",
            table: "Exchanges");

        migrationBuilder.DropColumn(
            name: "Payment_PlatformShareCents",
            schema: "exchanges",
            table: "Exchanges");

        migrationBuilder.DropColumn(
            name: "Payment_SessionId",
            schema: "exchanges",
            table: "Exchanges");
    }
}
