using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Catalogue.Data.Migrations;

/// <inheritdoc />
public partial class _20270101101226_AddBuyingGroupLifecycleTimestamps : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "ArchivedAtUtc",
            schema: "catalogue",
            table: "BuyingGroups",
            type: "datetimeoffset",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "ClosedAtUtc",
            schema: "catalogue",
            table: "BuyingGroups",
            type: "datetimeoffset",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_BuyingGroups_Status_ClosedAtUtc_Id",
            schema: "catalogue",
            table: "BuyingGroups",
            columns: new[] { "Status", "ClosedAtUtc", "Id" },
            filter: "[ArchivedAtUtc] IS NULL AND [ClosedAtUtc] IS NOT NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_BuyingGroups_Status_ClosedAtUtc_Id",
            schema: "catalogue",
            table: "BuyingGroups");

        migrationBuilder.DropColumn(
            name: "ArchivedAtUtc",
            schema: "catalogue",
            table: "BuyingGroups");

        migrationBuilder.DropColumn(
            name: "ClosedAtUtc",
            schema: "catalogue",
            table: "BuyingGroups");
    }
}
