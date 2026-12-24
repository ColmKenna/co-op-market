using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Web.Sessions.Data.Migrations;

/// <inheritdoc />
public partial class AddEndedSessions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(
            name: "website");

        migrationBuilder.CreateTable(
            name: "EndedSessions",
            schema: "website",
            columns: table => new
            {
                Key = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false, collation: "Latin1_General_100_BIN2"),
                EndedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_EndedSessions", x => x.Key);
            });

        migrationBuilder.CreateIndex(
            name: "IX_EndedSessions_EndedAtUtc",
            schema: "website",
            table: "EndedSessions",
            column: "EndedAtUtc");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "EndedSessions",
            schema: "website");
    }
}
