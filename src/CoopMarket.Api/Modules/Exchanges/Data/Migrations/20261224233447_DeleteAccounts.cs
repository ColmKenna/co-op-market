using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Exchanges.Data.Migrations;

/// <inheritdoc />
public partial class DeleteAccounts : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "IsDeleted",
            schema: "exchanges",
            table: "Messages",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<bool>(
            name: "MustErase",
            schema: "exchanges",
            table: "Messages",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateIndex(
            name: "IX_Messages_MustErase",
            schema: "exchanges",
            table: "Messages",
            column: "MustErase",
            filter: "[MustErase] = 1");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Messages_MustErase",
            schema: "exchanges",
            table: "Messages");

        migrationBuilder.DropColumn(
            name: "IsDeleted",
            schema: "exchanges",
            table: "Messages");

        migrationBuilder.DropColumn(
            name: "MustErase",
            schema: "exchanges",
            table: "Messages");
    }
}
