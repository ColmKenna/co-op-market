using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Commerce.Data.Migrations;

/// <inheritdoc />
public partial class _20270101164003_AddSalesTerritories : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "SalesTerritories",
            schema: "commerce",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                WholesalerBusinessId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                NormalizedName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                Description = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                IsActive = table.Column<bool>(type: "bit", nullable: false),
                CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                DeactivatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SalesTerritories", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "SalesTerritoryCounties",
            schema: "commerce",
            columns: table => new
            {
                TerritoryId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                County = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SalesTerritoryCounties", x => new { x.TerritoryId, x.County });
                table.ForeignKey(
                    name: "FK_SalesTerritoryCounties_SalesTerritories_TerritoryId",
                    column: x => x.TerritoryId,
                    principalSchema: "commerce",
                    principalTable: "SalesTerritories",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_SalesTerritories_UniqueNamePerWholesaler",
            schema: "commerce",
            table: "SalesTerritories",
            columns: new[] { "WholesalerBusinessId", "NormalizedName" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "SalesTerritoryCounties",
            schema: "commerce");

        migrationBuilder.DropTable(
            name: "SalesTerritories",
            schema: "commerce");
    }
}
