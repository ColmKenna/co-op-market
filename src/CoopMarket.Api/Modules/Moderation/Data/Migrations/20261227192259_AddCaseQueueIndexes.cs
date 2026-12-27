using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Moderation.Data.Migrations;

/// <inheritdoc />
public partial class _20261227192259_AddCaseQueueIndexes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Cases_ClosedAtUtc",
            schema: "moderation",
            table: "Cases");

        migrationBuilder.CreateIndex(
            name: "IX_Cases_ClosedAtUtc",
            schema: "moderation",
            table: "Cases",
            columns: new[] { "ClosedAtUtc", "Id" },
            descending: new[] { true, false })
            .Annotation("SqlServer:Include", new[] { "Outcome" });

        migrationBuilder.CreateIndex(
            name: "IX_Cases_OpenQueue",
            schema: "moderation",
            table: "Cases",
            columns: new[] { "Severity", "OpenedAtUtc", "Id" },
            descending: new[] { true, false, false },
            filter: "[Outcome] IS NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Cases_ClosedAtUtc",
            schema: "moderation",
            table: "Cases");

        migrationBuilder.DropIndex(
            name: "IX_Cases_OpenQueue",
            schema: "moderation",
            table: "Cases");

        migrationBuilder.CreateIndex(
            name: "IX_Cases_ClosedAtUtc",
            schema: "moderation",
            table: "Cases",
            column: "ClosedAtUtc");
    }
}
