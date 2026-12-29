using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Commerce.Data.Migrations;

/// <inheritdoc />
public partial class _20261229181535_IndexVisibleBusinessNames : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_Businesses_Name_Id",
            schema: "commerce",
            table: "Businesses",
            columns: new[] { "Name", "Id" },
            filter: "[IsComplete] = 1 AND [IsHidden] = 0")
            .Annotation("SqlServer:Include", new[] { "OwnerMemberId", "Place" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Businesses_Name_Id",
            schema: "commerce",
            table: "Businesses");
    }
}
