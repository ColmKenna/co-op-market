using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Exchanges.Data.Migrations;

/// <inheritdoc />
public partial class AddReviews : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "ReturnedAtUtc",
            schema: "exchanges",
            table: "Exchanges",
            type: "datetimeoffset",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "Reviews",
            schema: "exchanges",
            columns: table => new
            {
                ExchangeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                AuthorId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                SubjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Rating = table.Column<int>(type: "int", nullable: false),
                Comment = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                EditedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Reviews", x => new { x.ExchangeId, x.AuthorId });
                table.ForeignKey(
                    name: "FK_Reviews_Exchanges_ExchangeId",
                    column: x => x.ExchangeId,
                    principalSchema: "exchanges",
                    principalTable: "Exchanges",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Reviews_SubjectId_CreatedAtUtc",
            schema: "exchanges",
            table: "Reviews",
            columns: new[] { "SubjectId", "CreatedAtUtc" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "Reviews",
            schema: "exchanges");

        migrationBuilder.DropColumn(
            name: "ReturnedAtUtc",
            schema: "exchanges",
            table: "Exchanges");
    }
}
