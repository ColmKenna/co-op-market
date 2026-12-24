using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Exchanges.Data.Migrations;

/// <inheritdoc />
public partial class CloseForSuspended : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "ToldOfSuspensionId",
            schema: "exchanges",
            table: "Exchanges",
            type: "uniqueidentifier",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "WasMemberUnavailable",
            schema: "exchanges",
            table: "Exchanges",
            type: "bit",
            nullable: false,
            defaultValue: false);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "ToldOfSuspensionId",
            schema: "exchanges",
            table: "Exchanges");

        migrationBuilder.DropColumn(
            name: "WasMemberUnavailable",
            schema: "exchanges",
            table: "Exchanges");
    }
}
