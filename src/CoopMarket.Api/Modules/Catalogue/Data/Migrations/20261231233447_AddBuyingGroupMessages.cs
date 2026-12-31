using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Catalogue.Data.Migrations;

/// <inheritdoc />
public partial class _20261231233447_AddBuyingGroupMessages : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "BuyingGroupMessages",
            schema: "catalogue",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                GroupId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                AuthorId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                Text = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: false),
                SentAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_BuyingGroupMessages", x => x.Id);
                table.ForeignKey(
                    name: "FK_BuyingGroupMessages_BuyingGroups_GroupId",
                    column: x => x.GroupId,
                    principalSchema: "catalogue",
                    principalTable: "BuyingGroups",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_BuyingGroupMessages_AuthorId_GroupId",
            schema: "catalogue",
            table: "BuyingGroupMessages",
            columns: new[] { "AuthorId", "GroupId" });

        migrationBuilder.CreateIndex(
            name: "IX_BuyingGroupMessages_GroupId_Id",
            schema: "catalogue",
            table: "BuyingGroupMessages",
            columns: new[] { "GroupId", "Id" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "BuyingGroupMessages",
            schema: "catalogue");
    }
}
