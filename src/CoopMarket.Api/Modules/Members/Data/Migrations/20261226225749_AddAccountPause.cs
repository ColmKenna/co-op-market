using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Members.Data.Migrations;

/// <inheritdoc />
public partial class _20261226225749_AddAccountPause : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "DeleteAtUtc",
            schema: "members",
            table: "Departures",
            type: "datetimeoffset",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "WarningSentAtUtc",
            schema: "members",
            table: "Departures",
            type: "datetimeoffset",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_Departures_FinishedAtUtc_DeleteAtUtc",
            schema: "members",
            table: "Departures",
            columns: new[] { "FinishedAtUtc", "DeleteAtUtc" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Departures_FinishedAtUtc_DeleteAtUtc",
            schema: "members",
            table: "Departures");

        migrationBuilder.DropColumn(
            name: "DeleteAtUtc",
            schema: "members",
            table: "Departures");

        migrationBuilder.DropColumn(
            name: "WarningSentAtUtc",
            schema: "members",
            table: "Departures");
    }
}
