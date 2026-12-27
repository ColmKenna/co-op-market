using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Commerce.Data.Migrations;

/// <inheritdoc />
public partial class _20261227210434_AddPhone : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Phone",
            schema: "commerce",
            table: "Businesses",
            type: "nvarchar(30)",
            maxLength: 30,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Phone",
            schema: "commerce",
            table: "BusinessChanges",
            type: "nvarchar(30)",
            maxLength: 30,
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "Phone",
            schema: "commerce",
            table: "Businesses");

        migrationBuilder.DropColumn(
            name: "Phone",
            schema: "commerce",
            table: "BusinessChanges");
    }
}
