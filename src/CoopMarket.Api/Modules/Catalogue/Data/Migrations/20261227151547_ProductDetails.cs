using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Catalogue.Data.Migrations;

/// <inheritdoc />
public partial class _20261227151547_ProductDetails : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Brand",
            schema: "catalogue",
            table: "Products",
            type: "nvarchar(100)",
            maxLength: 100,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Highlights",
            schema: "catalogue",
            table: "Products",
            type: "nvarchar(500)",
            maxLength: 500,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Specifications",
            schema: "catalogue",
            table: "Products",
            type: "nvarchar(4000)",
            maxLength: 4000,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Tags",
            schema: "catalogue",
            table: "Products",
            type: "nvarchar(250)",
            maxLength: 250,
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "Brand",
            schema: "catalogue",
            table: "Products");

        migrationBuilder.DropColumn(
            name: "Highlights",
            schema: "catalogue",
            table: "Products");

        migrationBuilder.DropColumn(
            name: "Specifications",
            schema: "catalogue",
            table: "Products");

        migrationBuilder.DropColumn(
            name: "Tags",
            schema: "catalogue",
            table: "Products");
    }
}
