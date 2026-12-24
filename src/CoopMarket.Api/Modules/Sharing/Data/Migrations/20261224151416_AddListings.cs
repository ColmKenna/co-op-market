using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Sharing.Data.Migrations;

/// <inheritdoc />
public partial class AddListings : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(
            name: "sharing");

        migrationBuilder.CreateTable(
            name: "Listings",
            schema: "sharing",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                MemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Title = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                Description = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: false),
                IsAvailable = table.Column<bool>(type: "bit", nullable: false),
                PublishedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                Area_Latitude = table.Column<double>(type: "float", nullable: false),
                Area_Longitude = table.Column<double>(type: "float", nullable: false),
                Area_Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Listings", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Photos",
            schema: "sharing",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ListingId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Position = table.Column<int>(type: "int", nullable: false),
                Content = table.Column<byte[]>(type: "varbinary(max)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Photos", x => x.Id);
                table.ForeignKey(
                    name: "FK_Photos_Listings_ListingId",
                    column: x => x.ListingId,
                    principalSchema: "sharing",
                    principalTable: "Listings",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Listings_MemberId_PublishedAtUtc",
            schema: "sharing",
            table: "Listings",
            columns: new[] { "MemberId", "PublishedAtUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_Photos_ListingId",
            schema: "sharing",
            table: "Photos",
            column: "ListingId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "Photos",
            schema: "sharing");

        migrationBuilder.DropTable(
            name: "Listings",
            schema: "sharing");
    }
}
