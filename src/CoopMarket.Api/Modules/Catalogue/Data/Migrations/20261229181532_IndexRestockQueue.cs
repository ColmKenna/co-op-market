using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Catalogue.Data.Migrations;

/// <inheritdoc />
public partial class _20261229181532_IndexRestockQueue : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_RestockRequests_RequestedAtUtc_Id",
            schema: "catalogue",
            table: "RestockRequests",
            columns: new[] { "RequestedAtUtc", "Id" })
            .Annotation("SqlServer:Include", new[] { "ProductId", "MemberId" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_RestockRequests_RequestedAtUtc_Id",
            schema: "catalogue",
            table: "RestockRequests");
    }
}
