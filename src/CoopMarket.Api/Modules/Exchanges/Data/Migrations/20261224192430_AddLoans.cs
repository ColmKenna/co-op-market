using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Exchanges.Data.Migrations;

/// <inheritdoc />
public partial class AddLoans : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Exchanges_MustReleaseListing",
            schema: "exchanges",
            table: "Exchanges");

        migrationBuilder.RenameColumn(
            name: "MustReleaseListing",
            schema: "exchanges",
            table: "Exchanges",
            newName: "MustUpdateListing");

        migrationBuilder.AddColumn<DateOnly>(
            name: "DueOn",
            schema: "exchanges",
            table: "Exchanges",
            type: "date",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "IsOverdueAlertSent",
            schema: "exchanges",
            table: "Exchanges",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<DateOnly>(
            name: "RemindOn",
            schema: "exchanges",
            table: "Exchanges",
            type: "date",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "SeekerConfirmedAtUtc",
            schema: "exchanges",
            table: "Exchanges",
            type: "datetimeoffset",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "SharerConfirmedAtUtc",
            schema: "exchanges",
            table: "Exchanges",
            type: "datetimeoffset",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_Exchanges_DueOn",
            schema: "exchanges",
            table: "Exchanges",
            column: "DueOn",
            filter: "[Status] = 4");

        migrationBuilder.CreateIndex(
            name: "IX_Exchanges_MustUpdateListing",
            schema: "exchanges",
            table: "Exchanges",
            column: "MustUpdateListing",
            filter: "[MustUpdateListing] = 1");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Exchanges_DueOn",
            schema: "exchanges",
            table: "Exchanges");

        migrationBuilder.DropIndex(
            name: "IX_Exchanges_MustUpdateListing",
            schema: "exchanges",
            table: "Exchanges");

        migrationBuilder.DropColumn(
            name: "DueOn",
            schema: "exchanges",
            table: "Exchanges");

        migrationBuilder.DropColumn(
            name: "IsOverdueAlertSent",
            schema: "exchanges",
            table: "Exchanges");

        migrationBuilder.DropColumn(
            name: "RemindOn",
            schema: "exchanges",
            table: "Exchanges");

        migrationBuilder.DropColumn(
            name: "SeekerConfirmedAtUtc",
            schema: "exchanges",
            table: "Exchanges");

        migrationBuilder.DropColumn(
            name: "SharerConfirmedAtUtc",
            schema: "exchanges",
            table: "Exchanges");

        migrationBuilder.RenameColumn(
            name: "MustUpdateListing",
            schema: "exchanges",
            table: "Exchanges",
            newName: "MustReleaseListing");

        migrationBuilder.CreateIndex(
            name: "IX_Exchanges_MustReleaseListing",
            schema: "exchanges",
            table: "Exchanges",
            column: "MustReleaseListing",
            filter: "[MustReleaseListing] = 1");
    }
}
