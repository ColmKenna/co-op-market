using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Sharing.Data.Migrations;

/// <inheritdoc />
public partial class _20261231123512_AddListingInterests : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Interests",
            schema: "sharing",
            columns: table => new
            {
                ListingId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                MemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Interests", x => new { x.ListingId, x.MemberId });
                table.ForeignKey(
                    name: "FK_Interests_Listings_ListingId",
                    column: x => x.ListingId,
                    principalSchema: "sharing",
                    principalTable: "Listings",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Interests_MemberId_CreatedAtUtc",
            schema: "sharing",
            table: "Interests",
            columns: new[] { "MemberId", "CreatedAtUtc" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "Interests",
            schema: "sharing");
    }
}
