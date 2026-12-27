using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Ordering.Data.Migrations;

/// <inheritdoc />
public partial class _20261227201436_AddCarts : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(
            name: "ordering");

        migrationBuilder.CreateTable(
            name: "Carts",
            schema: "ordering",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                MemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Role = table.Column<int>(type: "int", nullable: false),
                ChangedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Carts", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "CartLines",
            schema: "ordering",
            columns: table => new
            {
                CartId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                BusinessId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Name = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                Unit = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                Quantity = table.Column<int>(type: "int", nullable: false),
                PriceSeen = table.Column<decimal>(type: "decimal(12,2)", precision: 12, scale: 2, nullable: false),
                AddedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CartLines", x => new { x.CartId, x.ProductId });
                table.CheckConstraint("CK_CartLines_Quantity", "[Quantity] >= 1");
                table.ForeignKey(
                    name: "FK_CartLines_Carts_CartId",
                    column: x => x.CartId,
                    principalSchema: "ordering",
                    principalTable: "Carts",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_CartLines_BusinessId",
            schema: "ordering",
            table: "CartLines",
            column: "BusinessId");

        migrationBuilder.CreateIndex(
            name: "IX_Carts_MemberId_Role",
            schema: "ordering",
            table: "Carts",
            columns: new[] { "MemberId", "Role" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "CartLines",
            schema: "ordering");

        migrationBuilder.DropTable(
            name: "Carts",
            schema: "ordering");
    }
}
