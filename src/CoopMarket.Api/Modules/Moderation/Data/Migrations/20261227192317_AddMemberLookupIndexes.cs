using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Moderation.Data.Migrations;

/// <inheritdoc />
public partial class _20261227192317_AddMemberLookupIndexes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_Reports_ReporterId_ReportedAtUtc",
            schema: "moderation",
            table: "Reports",
            columns: new[] { "ReporterId", "ReportedAtUtc" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Reports_ReporterId_ReportedAtUtc",
            schema: "moderation",
            table: "Reports");
    }
}
