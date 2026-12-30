using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Exchanges.Data.Migrations;

/// <inheritdoc />
public partial class _20261230131537_AddCommission : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "PlatformShareCents",
            schema: "exchanges",
            table: "Messages",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "Payment_PlatformRefundCents",
            schema: "exchanges",
            table: "Exchanges",
            type: "int",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "PlatformShareCents",
            schema: "exchanges",
            table: "Messages");

        migrationBuilder.DropColumn(
            name: "Payment_PlatformRefundCents",
            schema: "exchanges",
            table: "Exchanges");
    }
}
