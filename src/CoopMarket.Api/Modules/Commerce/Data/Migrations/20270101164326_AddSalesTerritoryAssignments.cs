using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Commerce.Data.Migrations;

/// <inheritdoc />
public partial class _20270101164326_AddSalesTerritoryAssignments : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "SalesTerritoryAssignmentAudits",
            schema: "commerce",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                TerritoryId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                WholesalerBusinessId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                SalespersonMemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Action = table.Column<int>(type: "int", nullable: false),
                ActorMemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OccurredAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SalesTerritoryAssignmentAudits", x => x.Id);
                table.CheckConstraint("CK_SalesTerritoryAssignmentAudits_ValidAction", "[Action] IN (1, 2)");
                table.ForeignKey(
                    name: "FK_SalesTerritoryAssignmentAudits_SalesTerritories_TerritoryId",
                    column: x => x.TerritoryId,
                    principalSchema: "commerce",
                    principalTable: "SalesTerritories",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "SalesTerritoryAssignments",
            schema: "commerce",
            columns: table => new
            {
                TerritoryId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                SalespersonMemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                WholesalerBusinessId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                AssignedByMemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                AssignedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SalesTerritoryAssignments", x => new { x.TerritoryId, x.SalespersonMemberId });
                table.ForeignKey(
                    name: "FK_SalesTerritoryAssignments_SalesTerritories_TerritoryId",
                    column: x => x.TerritoryId,
                    principalSchema: "commerce",
                    principalTable: "SalesTerritories",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_SalesTerritoryAssignmentAudits_TerritoryId",
            schema: "commerce",
            table: "SalesTerritoryAssignmentAudits",
            column: "TerritoryId");

        migrationBuilder.CreateIndex(
            name: "IX_SalesTerritoryAssignmentAudits_WholesalerBusinessId_OccurredAtUtc",
            schema: "commerce",
            table: "SalesTerritoryAssignmentAudits",
            columns: new[] { "WholesalerBusinessId", "OccurredAtUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_SalesTerritoryAssignments_SalespersonMemberId_WholesalerBusinessId",
            schema: "commerce",
            table: "SalesTerritoryAssignments",
            columns: new[] { "SalespersonMemberId", "WholesalerBusinessId" });

        migrationBuilder.CreateIndex(
            name: "IX_SalesTerritoryAssignments_WholesalerBusinessId_TerritoryId",
            schema: "commerce",
            table: "SalesTerritoryAssignments",
            columns: new[] { "WholesalerBusinessId", "TerritoryId" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "SalesTerritoryAssignmentAudits",
            schema: "commerce");

        migrationBuilder.DropTable(
            name: "SalesTerritoryAssignments",
            schema: "commerce");
    }
}
