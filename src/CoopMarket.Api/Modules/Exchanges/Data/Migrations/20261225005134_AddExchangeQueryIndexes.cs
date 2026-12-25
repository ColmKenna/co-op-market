using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Exchanges.Data.Migrations;

/// <inheritdoc />
public partial class _20261225005134_AddExchangeQueryIndexes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Requests_SeekerId",
            schema: "exchanges",
            table: "Requests");

        migrationBuilder.DropIndex(
            name: "IX_Requests_SharerId",
            schema: "exchanges",
            table: "Requests");

        migrationBuilder.DropIndex(
            name: "IX_Exchanges_DueOn",
            schema: "exchanges",
            table: "Exchanges");

        migrationBuilder.CreateIndex(
            name: "IX_Requests_ListingId_Status",
            schema: "exchanges",
            table: "Requests",
            columns: new[] { "ListingId", "Status" });

        migrationBuilder.CreateIndex(
            name: "IX_Requests_RemindAtUtc",
            schema: "exchanges",
            table: "Requests",
            column: "RemindAtUtc",
            filter: "[Status] = 0 AND [RemindAtUtc] IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_Requests_SeekerId_Status_CreatedAtUtc",
            schema: "exchanges",
            table: "Requests",
            columns: new[] { "SeekerId", "Status", "CreatedAtUtc" },
            descending: new[] { false, false, true })
            .Annotation("SqlServer:Include", new[] { "ListingId", "ExpiresAtUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_Requests_SharerId_Status_CreatedAtUtc",
            schema: "exchanges",
            table: "Requests",
            columns: new[] { "SharerId", "Status", "CreatedAtUtc" },
            descending: new[] { false, false, true })
            .Annotation("SqlServer:Include", new[] { "ListingId", "ExpiresAtUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_Exchanges_DueOn",
            schema: "exchanges",
            table: "Exchanges",
            column: "DueOn",
            filter: "[Status] = 4 AND [IsOverdueAlertSent] = 0");

        migrationBuilder.CreateIndex(
            name: "IX_Exchanges_RemindOn",
            schema: "exchanges",
            table: "Exchanges",
            column: "RemindOn",
            filter: "[Status] = 4 AND [RemindOn] IS NOT NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Requests_ListingId_Status",
            schema: "exchanges",
            table: "Requests");

        migrationBuilder.DropIndex(
            name: "IX_Requests_RemindAtUtc",
            schema: "exchanges",
            table: "Requests");

        migrationBuilder.DropIndex(
            name: "IX_Requests_SeekerId_Status_CreatedAtUtc",
            schema: "exchanges",
            table: "Requests");

        migrationBuilder.DropIndex(
            name: "IX_Requests_SharerId_Status_CreatedAtUtc",
            schema: "exchanges",
            table: "Requests");

        migrationBuilder.DropIndex(
            name: "IX_Exchanges_DueOn",
            schema: "exchanges",
            table: "Exchanges");

        migrationBuilder.DropIndex(
            name: "IX_Exchanges_RemindOn",
            schema: "exchanges",
            table: "Exchanges");

        migrationBuilder.CreateIndex(
            name: "IX_Requests_SeekerId",
            schema: "exchanges",
            table: "Requests",
            column: "SeekerId");

        migrationBuilder.CreateIndex(
            name: "IX_Requests_SharerId",
            schema: "exchanges",
            table: "Requests",
            column: "SharerId");

        migrationBuilder.CreateIndex(
            name: "IX_Exchanges_DueOn",
            schema: "exchanges",
            table: "Exchanges",
            column: "DueOn",
            filter: "[Status] = 4");
    }
}
