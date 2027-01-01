using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Catalogue.Data.Migrations;

/// <inheritdoc />
public partial class _20270101115138_AddGroupOrderManifestInvoiceLink : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "InvoiceNumber",
            schema: "catalogue",
            table: "GroupOrderManifests",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "OrderId",
            schema: "catalogue",
            table: "GroupOrderManifests",
            type: "uniqueidentifier",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_GroupOrderManifests_OrderId",
            schema: "catalogue",
            table: "GroupOrderManifests",
            column: "OrderId",
            filter: "[OrderId] IS NOT NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_GroupOrderManifests_OrderId",
            schema: "catalogue",
            table: "GroupOrderManifests");

        migrationBuilder.DropColumn(
            name: "InvoiceNumber",
            schema: "catalogue",
            table: "GroupOrderManifests");

        migrationBuilder.DropColumn(
            name: "OrderId",
            schema: "catalogue",
            table: "GroupOrderManifests");
    }
}
