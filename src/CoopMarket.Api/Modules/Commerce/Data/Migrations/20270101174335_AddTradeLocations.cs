using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Commerce.Data.Migrations;

/// <inheritdoc />
public partial class _20270101174335_AddTradeLocations : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "TradeLocations",
            schema: "commerce",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                WholesalerBusinessId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                RetailerBusinessId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                RetailerMemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                Name = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                AddressLine1 = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                AddressLine2 = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: true),
                Town = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                County = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                Postcode = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                ContactName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                ContactPhone = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: true),
                PrimarySalespersonMemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                PrimaryAssignedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                PrimaryAssignedByMemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                IsActive = table.Column<bool>(type: "bit", nullable: false),
                LastVisitedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_TradeLocations", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_TradeLocations_PrimarySalespersonMemberId_WholesalerBusinessId",
            schema: "commerce",
            table: "TradeLocations",
            columns: new[] { "PrimarySalespersonMemberId", "WholesalerBusinessId" });

        migrationBuilder.CreateIndex(
            name: "IX_TradeLocations_WholesalerBusinessId_IsActive_Name",
            schema: "commerce",
            table: "TradeLocations",
            columns: new[] { "WholesalerBusinessId", "IsActive", "Name" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "TradeLocations",
            schema: "commerce");
    }
}
