using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Catalogue.Data.Migrations;

/// <inheritdoc />
public partial class _20261227005703_InitialCreate : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(
            name: "catalogue");

        migrationBuilder.CreateTable(
            name: "Categories",
            schema: "catalogue",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ParentId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                Name = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false, collation: "Latin1_General_100_CI_AS")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Categories", x => x.Id);
                table.ForeignKey(
                    name: "FK_Categories_Categories_ParentId",
                    column: x => x.ParentId,
                    principalSchema: "catalogue",
                    principalTable: "Categories",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "Products",
            schema: "catalogue",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                BusinessId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                SellerRole = table.Column<int>(type: "int", nullable: false),
                Name = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                Description = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: false),
                Sku = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false, collation: "Latin1_General_100_CI_AS"),
                Unit = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                MinimumOrderQuantity = table.Column<int>(type: "int", nullable: false),
                CategoryId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                State = table.Column<int>(type: "int", nullable: false),
                PublishOnCompletion = table.Column<bool>(type: "bit", nullable: false),
                CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Products", x => x.Id);
                table.CheckConstraint("CK_Products_Minimum", "[MinimumOrderQuantity] >= 1");
                table.ForeignKey(
                    name: "FK_Products_Categories_CategoryId",
                    column: x => x.CategoryId,
                    principalSchema: "catalogue",
                    principalTable: "Categories",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Categories_ParentId_Name",
            schema: "catalogue",
            table: "Categories",
            columns: new[] { "ParentId", "Name" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Products_BusinessId_SellerRole_CreatedAtUtc",
            schema: "catalogue",
            table: "Products",
            columns: new[] { "BusinessId", "SellerRole", "CreatedAtUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_Products_BusinessId_Sku",
            schema: "catalogue",
            table: "Products",
            columns: new[] { "BusinessId", "Sku" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Products_CategoryId",
            schema: "catalogue",
            table: "Products",
            column: "CategoryId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "Products",
            schema: "catalogue");

        migrationBuilder.DropTable(
            name: "Categories",
            schema: "catalogue");
    }
}
