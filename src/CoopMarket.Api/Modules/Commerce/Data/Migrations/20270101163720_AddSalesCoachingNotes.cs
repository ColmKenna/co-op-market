using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Commerce.Data.Migrations;

/// <inheritdoc />
public partial class _20270101163720_AddSalesCoachingNotes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "SalesCoachingNotes",
            schema: "commerce",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                WholesalerBusinessId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                SalespersonMemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                AuthorMemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Note = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: false),
                CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SalesCoachingNotes", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_SalesCoachingNotes_AuthorMemberId",
            schema: "commerce",
            table: "SalesCoachingNotes",
            column: "AuthorMemberId");

        migrationBuilder.CreateIndex(
            name: "IX_SalesCoachingNotes_WholesalerBusinessId_SalespersonMemberId_CreatedAtUtc",
            schema: "commerce",
            table: "SalesCoachingNotes",
            columns: new[] { "WholesalerBusinessId", "SalespersonMemberId", "CreatedAtUtc" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "SalesCoachingNotes",
            schema: "commerce");
    }
}
