using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Sharing.Data.Migrations;

/// <inheritdoc />
public partial class _20261225005356_AddNearbySearchIndexes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Photos_ListingId",
            schema: "sharing",
            table: "Photos");

        migrationBuilder.CreateIndex(
            name: "IX_Photos_ListingId_Position",
            schema: "sharing",
            table: "Photos",
            columns: new[] { "ListingId", "Position" });

        migrationBuilder.CreateIndex(
            name: "IX_Listings_NearbyAvailable",
            schema: "sharing",
            table: "Listings",
            columns: new[] { "IsHidden", "Area_Latitude", "Area_Longitude" },
            filter: "[IsAvailable] = 1")
            .Annotation("SqlServer:Include", new[] { "MemberId", "Kind", "Title", "Quantity", "UseBy", "Area_Name", "PromisedTo", "IsOnLoan", "PublishedAtUtc" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Photos_ListingId_Position",
            schema: "sharing",
            table: "Photos");

        migrationBuilder.DropIndex(
            name: "IX_Listings_NearbyAvailable",
            schema: "sharing",
            table: "Listings");

        migrationBuilder.CreateIndex(
            name: "IX_Photos_ListingId",
            schema: "sharing",
            table: "Photos",
            column: "ListingId");
    }
}
