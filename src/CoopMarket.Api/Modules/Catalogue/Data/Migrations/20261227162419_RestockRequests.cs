using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Catalogue.Data.Migrations;

/// <inheritdoc />
public partial class _20261227162419_RestockRequests : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "RestockRequests",
            schema: "catalogue",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                MemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                RequestedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_RestockRequests", x => x.Id);
                table.ForeignKey(
                    name: "FK_RestockRequests_Products_ProductId",
                    column: x => x.ProductId,
                    principalSchema: "catalogue",
                    principalTable: "Products",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_RestockRequests_MemberId",
            schema: "catalogue",
            table: "RestockRequests",
            column: "MemberId");

        migrationBuilder.CreateIndex(
            name: "IX_RestockRequests_ProductId_MemberId",
            schema: "catalogue",
            table: "RestockRequests",
            columns: new[] { "ProductId", "MemberId" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "RestockRequests",
            schema: "catalogue");
    }
}
