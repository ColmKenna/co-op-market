using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Members.Data.Migrations;

/// <inheritdoc />
public partial class AddBlocks : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Blocks",
            schema: "members",
            columns: table => new
            {
                BlockerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                BlockedId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Blocks", x => new { x.BlockerId, x.BlockedId });
                table.CheckConstraint("CK_Blocks_NotOneself", "[BlockerId] <> [BlockedId]");
                table.ForeignKey(
                    name: "FK_Blocks_Members_BlockedId",
                    column: x => x.BlockedId,
                    principalSchema: "members",
                    principalTable: "Members",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_Blocks_Members_BlockerId",
                    column: x => x.BlockerId,
                    principalSchema: "members",
                    principalTable: "Members",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Blocks_BlockedId",
            schema: "members",
            table: "Blocks",
            column: "BlockedId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "Blocks",
            schema: "members");
    }
}
