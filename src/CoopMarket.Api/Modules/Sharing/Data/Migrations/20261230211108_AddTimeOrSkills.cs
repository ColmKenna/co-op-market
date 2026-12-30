using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Sharing.Data.Migrations;

/// <inheritdoc />
public partial class _20261230211108_AddTimeOrSkills : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Listings_NearbyAvailable",
            schema: "sharing",
            table: "Listings");

        migrationBuilder.AddColumn<string>(
            name: "AvailabilityDescription",
            schema: "sharing",
            table: "Listings",
            type: "nvarchar(200)",
            maxLength: 200,
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_Listings_NearbyAvailable",
            schema: "sharing",
            table: "Listings",
            columns: new[] { "IsHidden", "Area_Latitude", "Area_Longitude" },
            filter: "[IsAvailable] = 1")
            .Annotation("SqlServer:Include", new[] { "MemberId", "Kind", "Title", "Quantity", "UseBy", "AvailabilityDescription", "Area_Name", "PromisedTo", "IsOnLoan", "PublishedAtUtc" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Listings_NearbyAvailable",
            schema: "sharing",
            table: "Listings");

        migrationBuilder.DropColumn(
            name: "AvailabilityDescription",
            schema: "sharing",
            table: "Listings");

        migrationBuilder.CreateIndex(
            name: "IX_Listings_NearbyAvailable",
            schema: "sharing",
            table: "Listings",
            columns: new[] { "IsHidden", "Area_Latitude", "Area_Longitude" },
            filter: "[IsAvailable] = 1")
            .Annotation("SqlServer:Include", new[] { "MemberId", "Kind", "Title", "Quantity", "UseBy", "Area_Name", "PromisedTo", "IsOnLoan", "PublishedAtUtc" });
    }
}
