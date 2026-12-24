using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Members.Data.Migrations;

/// <inheritdoc />
public partial class DeleteAccounts : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_Suspensions_Members_MemberId",
            schema: "members",
            table: "Suspensions");

        migrationBuilder.CreateTable(
            name: "Departures",
            schema: "members",
            columns: table => new
            {
                AccountId = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false, collation: "Latin1_General_100_BIN2"),
                MemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                StartedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                ConfirmedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                FinishedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Departures", x => x.AccountId);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Departures_MemberId",
            schema: "members",
            table: "Departures",
            column: "MemberId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "Departures",
            schema: "members");

        migrationBuilder.AddForeignKey(
            name: "FK_Suspensions_Members_MemberId",
            schema: "members",
            table: "Suspensions",
            column: "MemberId",
            principalSchema: "members",
            principalTable: "Members",
            principalColumn: "Id",
            onDelete: ReferentialAction.Cascade);
    }
}
