using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Catalogue.Data.Migrations;

/// <inheritdoc />
public partial class _20261227133603_Stock : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "AutoHide",
            schema: "catalogue",
            table: "Products",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<int>(
            name: "Available",
            schema: "catalogue",
            table: "Products",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<int>(
            name: "Incoming",
            schema: "catalogue",
            table: "Products",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<int>(
            name: "LowStockThreshold",
            schema: "catalogue",
            table: "Products",
            type: "int",
            nullable: false,
            defaultValue: 10);

        migrationBuilder.AddColumn<int>(
            name: "Reserved",
            schema: "catalogue",
            table: "Products",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "StockUpdatedAtUtc",
            schema: "catalogue",
            table: "Products",
            type: "datetimeoffset",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "OutgoingAlerts",
            schema: "catalogue",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                AlertId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                MemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Kind = table.Column<int>(type: "int", nullable: true),
                SubjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Title = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                ActorId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_OutgoingAlerts", x => x.Id);
            });

        migrationBuilder.AddCheckConstraint(
            name: "CK_Products_Stock",
            schema: "catalogue",
            table: "Products",
            sql: "[Available] >= [Reserved] AND [Reserved] >= 0 AND [Incoming] >= 0 AND [LowStockThreshold] > 0");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "OutgoingAlerts",
            schema: "catalogue");

        migrationBuilder.DropCheckConstraint(
            name: "CK_Products_Stock",
            schema: "catalogue",
            table: "Products");

        migrationBuilder.DropColumn(
            name: "AutoHide",
            schema: "catalogue",
            table: "Products");

        migrationBuilder.DropColumn(
            name: "Available",
            schema: "catalogue",
            table: "Products");

        migrationBuilder.DropColumn(
            name: "Incoming",
            schema: "catalogue",
            table: "Products");

        migrationBuilder.DropColumn(
            name: "LowStockThreshold",
            schema: "catalogue",
            table: "Products");

        migrationBuilder.DropColumn(
            name: "Reserved",
            schema: "catalogue",
            table: "Products");

        migrationBuilder.DropColumn(
            name: "StockUpdatedAtUtc",
            schema: "catalogue",
            table: "Products");
    }
}
