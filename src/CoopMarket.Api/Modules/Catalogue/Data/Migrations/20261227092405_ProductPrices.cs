using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Catalogue.Data.Migrations;

/// <inheritdoc />
public partial class _20261227092405_ProductPrices : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateOnly>(
            name: "SaleFrom",
            schema: "catalogue",
            table: "Products",
            type: "date",
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "SalePrice",
            schema: "catalogue",
            table: "Products",
            type: "decimal(12,2)",
            precision: 12,
            scale: 2,
            nullable: true);

        migrationBuilder.AddColumn<DateOnly>(
            name: "SaleUntil",
            schema: "catalogue",
            table: "Products",
            type: "date",
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "UnitPrice",
            schema: "catalogue",
            table: "Products",
            type: "decimal(12,2)",
            precision: 12,
            scale: 2,
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "VatRate",
            schema: "catalogue",
            table: "Products",
            type: "decimal(5,2)",
            precision: 5,
            scale: 2,
            nullable: false,
            defaultValue: 0m);

        migrationBuilder.CreateTable(
            name: "PriceTier",
            schema: "catalogue",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Role = table.Column<int>(type: "int", nullable: true),
                Quantity = table.Column<int>(type: "int", nullable: false),
                Price = table.Column<decimal>(type: "decimal(12,2)", precision: 12, scale: 2, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PriceTier", x => x.Id);
                table.ForeignKey(
                    name: "FK_PriceTier_Products_ProductId",
                    column: x => x.ProductId,
                    principalSchema: "catalogue",
                    principalTable: "Products",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_PriceTier_ProductId_Role_Quantity",
            schema: "catalogue",
            table: "PriceTier",
            columns: new[] { "ProductId", "Role", "Quantity" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "PriceTier",
            schema: "catalogue");

        migrationBuilder.DropColumn(
            name: "SaleFrom",
            schema: "catalogue",
            table: "Products");

        migrationBuilder.DropColumn(
            name: "SalePrice",
            schema: "catalogue",
            table: "Products");

        migrationBuilder.DropColumn(
            name: "SaleUntil",
            schema: "catalogue",
            table: "Products");

        migrationBuilder.DropColumn(
            name: "UnitPrice",
            schema: "catalogue",
            table: "Products");

        migrationBuilder.DropColumn(
            name: "VatRate",
            schema: "catalogue",
            table: "Products");
    }
}
