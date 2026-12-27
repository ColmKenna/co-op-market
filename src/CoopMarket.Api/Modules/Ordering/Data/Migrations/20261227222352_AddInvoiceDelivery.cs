using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Ordering.Data.Migrations;

/// <inheritdoc />
public partial class _20261227222352_AddInvoiceDelivery : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "EmailAttempts",
            schema: "ordering",
            table: "Invoices",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "EmailDueAtUtc",
            schema: "ordering",
            table: "Invoices",
            type: "datetimeoffset",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "PaymentInstructions",
            schema: "ordering",
            table: "Invoices",
            type: "nvarchar(500)",
            maxLength: 500,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "PaymentInstructions",
            schema: "ordering",
            table: "CreditSettings",
            type: "nvarchar(500)",
            maxLength: 500,
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_Invoices_EmailDueAtUtc",
            schema: "ordering",
            table: "Invoices",
            column: "EmailDueAtUtc",
            filter: "[EmailDueAtUtc] IS NOT NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Invoices_EmailDueAtUtc",
            schema: "ordering",
            table: "Invoices");

        migrationBuilder.DropColumn(
            name: "EmailAttempts",
            schema: "ordering",
            table: "Invoices");

        migrationBuilder.DropColumn(
            name: "EmailDueAtUtc",
            schema: "ordering",
            table: "Invoices");

        migrationBuilder.DropColumn(
            name: "PaymentInstructions",
            schema: "ordering",
            table: "Invoices");

        migrationBuilder.DropColumn(
            name: "PaymentInstructions",
            schema: "ordering",
            table: "CreditSettings");
    }
}
