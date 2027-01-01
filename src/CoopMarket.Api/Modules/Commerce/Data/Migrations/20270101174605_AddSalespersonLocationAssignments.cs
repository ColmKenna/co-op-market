using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Commerce.Data.Migrations;

/// <inheritdoc />
public partial class _20270101174605_AddSalespersonLocationAssignments : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "SalespersonLocationAssignments",
            schema: "commerce",
            columns: table => new
            {
                LocationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                SalespersonMemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                WholesalerBusinessId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                IsOutOfTerritory = table.Column<bool>(type: "bit", nullable: false),
                AssignedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SalespersonLocationAssignments", x => new { x.LocationId, x.SalespersonMemberId });
                table.ForeignKey(
                    name: "FK_SalespersonLocationAssignments_TradeLocations_LocationId",
                    column: x => x.LocationId,
                    principalSchema: "commerce",
                    principalTable: "TradeLocations",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_SalespersonLocationAssignments_SalespersonMemberId_WholesalerBusinessId",
            schema: "commerce",
            table: "SalespersonLocationAssignments",
            columns: new[] { "SalespersonMemberId", "WholesalerBusinessId" });

        migrationBuilder.CreateIndex(
            name: "IX_SalespersonLocationAssignments_WholesalerBusinessId_LocationId",
            schema: "commerce",
            table: "SalespersonLocationAssignments",
            columns: new[] { "WholesalerBusinessId", "LocationId" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "SalespersonLocationAssignments",
            schema: "commerce");
    }
}
