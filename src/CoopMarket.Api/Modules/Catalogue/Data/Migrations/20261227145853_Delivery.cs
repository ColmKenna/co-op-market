using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Catalogue.Data.Migrations;

/// <inheritdoc />
public partial class _20261227145853_Delivery : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "DeliverySettings",
            schema: "catalogue",
            columns: table => new
            {
                BusinessId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Version = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Collection = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DeliverySettings", x => x.BusinessId);
            });

        migrationBuilder.CreateTable(
            name: "DeliveryFees",
            schema: "catalogue",
            columns: table => new
            {
                BusinessId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                County = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                Amount = table.Column<decimal>(type: "decimal(12,2)", precision: 12, scale: 2, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DeliveryFees", x => new { x.BusinessId, x.County });
                table.ForeignKey(
                    name: "FK_DeliveryFees_DeliverySettings_BusinessId",
                    column: x => x.BusinessId,
                    principalSchema: "catalogue",
                    principalTable: "DeliverySettings",
                    principalColumn: "BusinessId",
                    onDelete: ReferentialAction.Cascade);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "DeliveryFees",
            schema: "catalogue");

        migrationBuilder.DropTable(
            name: "DeliverySettings",
            schema: "catalogue");
    }
}
