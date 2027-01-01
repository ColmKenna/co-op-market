using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Commerce.Data.Migrations;

/// <inheritdoc />
public partial class _20270101174846_AddLocationVisits : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "LocationVisits",
            schema: "commerce",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                LocationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                WholesalerBusinessId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                SalespersonMemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                VisitedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                Outcome = table.Column<int>(type: "int", nullable: false),
                Notes = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                IsOutOfTerritory = table.Column<bool>(type: "bit", nullable: false),
                LinkedOrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_LocationVisits", x => x.Id);
                table.CheckConstraint("CK_LocationVisits_ValidOutcome", "[Outcome] IN (1, 2, 3)");
                table.ForeignKey(
                    name: "FK_LocationVisits_TradeLocations_LocationId",
                    column: x => x.LocationId,
                    principalSchema: "commerce",
                    principalTable: "TradeLocations",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_LocationVisits_LocationId_VisitedAtUtc",
            schema: "commerce",
            table: "LocationVisits",
            columns: new[] { "LocationId", "VisitedAtUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_LocationVisits_WholesalerBusinessId_IsOutOfTerritory_VisitedAtUtc",
            schema: "commerce",
            table: "LocationVisits",
            columns: new[] { "WholesalerBusinessId", "IsOutOfTerritory", "VisitedAtUtc" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "LocationVisits",
            schema: "commerce");
    }
}
