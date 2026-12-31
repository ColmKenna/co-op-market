using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Ordering.Data.Migrations;

/// <inheritdoc />
public partial class _20261231165728_IndexOrderPages : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Orders_BusinessId_PlacedAtUtc",
            schema: "ordering",
            table: "Orders");

        migrationBuilder.DropIndex(
            name: "IX_Orders_BuyerId_PlacedAtUtc",
            schema: "ordering",
            table: "Orders");

        migrationBuilder.CreateIndex(
            name: "IX_Orders_BusinessId_PlacedAtUtc_Number",
            schema: "ordering",
            table: "Orders",
            columns: new[] { "BusinessId", "PlacedAtUtc", "Number" });

        migrationBuilder.CreateIndex(
            name: "IX_Orders_BuyerId_PlacedAtUtc_Number",
            schema: "ordering",
            table: "Orders",
            columns: new[] { "BuyerId", "PlacedAtUtc", "Number" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Orders_BusinessId_PlacedAtUtc_Number",
            schema: "ordering",
            table: "Orders");

        migrationBuilder.DropIndex(
            name: "IX_Orders_BuyerId_PlacedAtUtc_Number",
            schema: "ordering",
            table: "Orders");

        migrationBuilder.CreateIndex(
            name: "IX_Orders_BusinessId_PlacedAtUtc",
            schema: "ordering",
            table: "Orders",
            columns: new[] { "BusinessId", "PlacedAtUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_Orders_BuyerId_PlacedAtUtc",
            schema: "ordering",
            table: "Orders",
            columns: new[] { "BuyerId", "PlacedAtUtc" });
    }
}
