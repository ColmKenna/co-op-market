using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Ordering.Data.Migrations;

/// <inheritdoc />
public partial class _20261227223504_AddFulfilment : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "CancelReason",
            schema: "ordering",
            table: "Orders",
            type: "nvarchar(500)",
            maxLength: 500,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Courier",
            schema: "ordering",
            table: "Orders",
            type: "nvarchar(60)",
            maxLength: 60,
            nullable: true);

        migrationBuilder.AddColumn<DateOnly>(
            name: "ExpectedOn",
            schema: "ordering",
            table: "Orders",
            type: "date",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Tracking",
            schema: "ordering",
            table: "Orders",
            type: "nvarchar(60)",
            maxLength: 60,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "OrderSteps",
            schema: "ordering",
            columns: table => new
            {
                OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Status = table.Column<int>(type: "int", nullable: false),
                AtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_OrderSteps", x => new { x.OrderId, x.Status });
                table.ForeignKey(
                    name: "FK_OrderSteps_Orders_OrderId",
                    column: x => x.OrderId,
                    principalSchema: "ordering",
                    principalTable: "Orders",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "OrderSteps",
            schema: "ordering");

        migrationBuilder.DropColumn(
            name: "CancelReason",
            schema: "ordering",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "Courier",
            schema: "ordering",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "ExpectedOn",
            schema: "ordering",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "Tracking",
            schema: "ordering",
            table: "Orders");
    }
}
