using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Exchanges.Data.Migrations;

/// <inheritdoc />
public partial class _20261227192313_AddMemberLookupIndexes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_Reviews_AuthorId_CreatedAtUtc",
            schema: "exchanges",
            table: "Reviews",
            columns: new[] { "AuthorId", "CreatedAtUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_Messages_AuthorId",
            schema: "exchanges",
            table: "Messages",
            column: "AuthorId",
            filter: "[IsDeleted] = 0")
            .Annotation("SqlServer:Include", new[] { "ExchangeId" });

        migrationBuilder.CreateIndex(
            name: "IX_Exchanges_ClosedById",
            schema: "exchanges",
            table: "Exchanges",
            column: "ClosedById",
            filter: "[ClosedById] IS NOT NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Reviews_AuthorId_CreatedAtUtc",
            schema: "exchanges",
            table: "Reviews");

        migrationBuilder.DropIndex(
            name: "IX_Messages_AuthorId",
            schema: "exchanges",
            table: "Messages");

        migrationBuilder.DropIndex(
            name: "IX_Exchanges_ClosedById",
            schema: "exchanges",
            table: "Exchanges");
    }
}
