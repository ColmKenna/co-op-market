using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Exchanges.Data.Migrations;

/// <inheritdoc />
public partial class _20261227192303_AddClaimQueueIndexes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Claims_ClosedAtUtc",
            schema: "exchanges",
            table: "Claims");

        migrationBuilder.CreateIndex(
            name: "IX_Claims_ClosedAtUtc",
            schema: "exchanges",
            table: "Claims",
            columns: new[] { "ClosedAtUtc", "Id" },
            descending: new[] { true, false });

        migrationBuilder.CreateIndex(
            name: "IX_Claims_OpenQueue",
            schema: "exchanges",
            table: "Claims",
            columns: new[] { "RaisedAtUtc", "Id" },
            filter: "[ClosedAtUtc] IS NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Claims_ClosedAtUtc",
            schema: "exchanges",
            table: "Claims");

        migrationBuilder.DropIndex(
            name: "IX_Claims_OpenQueue",
            schema: "exchanges",
            table: "Claims");

        migrationBuilder.CreateIndex(
            name: "IX_Claims_ClosedAtUtc",
            schema: "exchanges",
            table: "Claims",
            column: "ClosedAtUtc");
    }
}
