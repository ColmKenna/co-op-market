using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Catalogue.Data.Migrations;

/// <inheritdoc />
public partial class _20261228030244_AddProductChanges : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ProductChanges",
            schema: "catalogue",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                MemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                Kind = table.Column<int>(type: "int", nullable: false),
                AtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ProductChanges", x => x.Id);
                table.ForeignKey(
                    name: "FK_ProductChanges_Products_ProductId",
                    column: x => x.ProductId,
                    principalSchema: "catalogue",
                    principalTable: "Products",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_ProductChanges_MemberId",
            schema: "catalogue",
            table: "ProductChanges",
            column: "MemberId");

        migrationBuilder.CreateIndex(
            name: "IX_ProductChanges_ProductId_AtUtc",
            schema: "catalogue",
            table: "ProductChanges",
            columns: new[] { "ProductId", "AtUtc" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ProductChanges",
            schema: "catalogue");
    }
}
