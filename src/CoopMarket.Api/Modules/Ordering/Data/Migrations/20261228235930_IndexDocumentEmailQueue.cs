using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Ordering.Data.Migrations;

/// <inheritdoc />
public partial class _20261228235930_IndexDocumentEmailQueue : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_DocumentEmails_DueAtUtc",
            schema: "ordering",
            table: "DocumentEmails");

        migrationBuilder.CreateIndex(
            name: "IX_DocumentEmails_DueAtUtc_Id",
            schema: "ordering",
            table: "DocumentEmails",
            columns: new[] { "DueAtUtc", "Id" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_DocumentEmails_DueAtUtc_Id",
            schema: "ordering",
            table: "DocumentEmails");

        migrationBuilder.CreateIndex(
            name: "IX_DocumentEmails_DueAtUtc",
            schema: "ordering",
            table: "DocumentEmails",
            column: "DueAtUtc");
    }
}
