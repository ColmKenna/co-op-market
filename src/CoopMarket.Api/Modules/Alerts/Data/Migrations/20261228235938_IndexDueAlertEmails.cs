using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Alerts.Data.Migrations;

/// <inheritdoc />
public partial class _20261228235938_IndexDueAlertEmails : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_EmailQueue_DueAtUtc",
            schema: "alerts",
            table: "EmailQueue");

        migrationBuilder.CreateIndex(
            name: "IX_EmailQueue_DueAtUtc_CreatedAtUtc_Id",
            schema: "alerts",
            table: "EmailQueue",
            columns: new[] { "DueAtUtc", "CreatedAtUtc", "Id" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_EmailQueue_DueAtUtc_CreatedAtUtc_Id",
            schema: "alerts",
            table: "EmailQueue");

        migrationBuilder.CreateIndex(
            name: "IX_EmailQueue_DueAtUtc",
            schema: "alerts",
            table: "EmailQueue",
            column: "DueAtUtc");
    }
}
