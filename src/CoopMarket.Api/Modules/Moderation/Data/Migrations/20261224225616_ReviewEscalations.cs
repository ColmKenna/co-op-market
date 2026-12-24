using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Moderation.Data.Migrations;

/// <inheritdoc />
public partial class ReviewEscalations : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "Review",
            schema: "moderation",
            table: "Cases",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "ReviewNote",
            schema: "moderation",
            table: "Cases",
            type: "nvarchar(1000)",
            maxLength: 1000,
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_Cases_Escalated",
            schema: "moderation",
            table: "Cases",
            column: "ClosedAtUtc",
            filter: "[Outcome] = 3 AND [Review] IS NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Cases_Escalated",
            schema: "moderation",
            table: "Cases");

        migrationBuilder.DropColumn(
            name: "Review",
            schema: "moderation",
            table: "Cases");

        migrationBuilder.DropColumn(
            name: "ReviewNote",
            schema: "moderation",
            table: "Cases");
    }
}
