using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Catalogue.Data.Migrations;

/// <inheritdoc />
public partial class _20270101101628_AddGroupSuggestionMatching : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "County",
            schema: "catalogue",
            table: "CategoryVisits",
            type: "nvarchar(32)",
            maxLength: 32,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "DismissedGroupSuggestions",
            schema: "catalogue",
            columns: table => new
            {
                MemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                GroupId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                DismissedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DismissedGroupSuggestions", x => new { x.MemberId, x.GroupId });
                table.ForeignKey(
                    name: "FK_DismissedGroupSuggestions_BuyingGroups_GroupId",
                    column: x => x.GroupId,
                    principalSchema: "catalogue",
                    principalTable: "BuyingGroups",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_CategoryVisits_Role_CategoryId_County",
            schema: "catalogue",
            table: "CategoryVisits",
            columns: new[] { "Role", "CategoryId", "County" });

        migrationBuilder.CreateIndex(
            name: "IX_DismissedGroupSuggestions_GroupId",
            schema: "catalogue",
            table: "DismissedGroupSuggestions",
            column: "GroupId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "DismissedGroupSuggestions",
            schema: "catalogue");

        migrationBuilder.DropIndex(
            name: "IX_CategoryVisits_Role_CategoryId_County",
            schema: "catalogue",
            table: "CategoryVisits");

        migrationBuilder.DropColumn(
            name: "County",
            schema: "catalogue",
            table: "CategoryVisits");
    }
}
