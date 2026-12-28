using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Catalogue.Data.Migrations;

/// <inheritdoc />
public partial class _20261228235248_IndexPublishedProductsAndDeliveryCounties : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_Products_BusinessId_SellerRole_CategoryId_Name_Id",
            schema: "catalogue",
            table: "Products",
            columns: new[] { "BusinessId", "SellerRole", "CategoryId", "Name", "Id" },
            filter: "[State] = 1 AND [UnitPrice] IS NOT NULL")
            .Annotation("SqlServer:Include", new[] { "Available", "Reserved", "AutoHide", "LowStockThreshold", "Unit", "MinimumOrderQuantity", "PublishedAtUtc", "UnitPrice", "SalePrice", "SaleFrom", "SaleUntil", "VatRate" });

        migrationBuilder.CreateIndex(
            name: "IX_DeliveryFees_County_BusinessId",
            schema: "catalogue",
            table: "DeliveryFees",
            columns: new[] { "County", "BusinessId" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Products_BusinessId_SellerRole_CategoryId_Name_Id",
            schema: "catalogue",
            table: "Products");

        migrationBuilder.DropIndex(
            name: "IX_DeliveryFees_County_BusinessId",
            schema: "catalogue",
            table: "DeliveryFees");
    }
}
