using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Ordering.Data.Migrations;

/// <inheritdoc />
public partial class _20270101115136_AddGroupPurchaseInvoices : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "GroupName",
            schema: "ordering",
            table: "Orders",
            type: "nvarchar(120)",
            maxLength: 120,
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "GroupOrderId",
            schema: "ordering",
            table: "Orders",
            type: "uniqueidentifier",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_Orders_GroupOrderId",
            schema: "ordering",
            table: "Orders",
            column: "GroupOrderId",
            filter: "[GroupOrderId] IS NOT NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Orders_GroupOrderId",
            schema: "ordering",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "GroupName",
            schema: "ordering",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "GroupOrderId",
            schema: "ordering",
            table: "Orders");
    }
}
