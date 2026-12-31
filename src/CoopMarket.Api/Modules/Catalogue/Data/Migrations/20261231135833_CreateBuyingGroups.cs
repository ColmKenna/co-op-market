using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Catalogue.Data.Migrations;

/// <inheritdoc />
public partial class _20261231135833_CreateBuyingGroups : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "BuyingGroups",
            schema: "catalogue",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OrganiserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Name = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                CategoryId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                Focus = table.Column<string>(type: "nvarchar(max)", nullable: false),
                TargetSize = table.Column<int>(type: "int", nullable: false),
                Scope = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                Deadline = table.Column<DateOnly>(type: "date", nullable: false),
                Status = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_BuyingGroups", x => x.Id);
                table.CheckConstraint("CK_BuyingGroups_Target", "[TargetSize] >= 2");
                table.ForeignKey(
                    name: "FK_BuyingGroups_Categories_CategoryId",
                    column: x => x.CategoryId,
                    principalSchema: "catalogue",
                    principalTable: "Categories",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "BuyingGroupMembers",
            schema: "catalogue",
            columns: table => new
            {
                GroupId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                MemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                PreferredProducts = table.Column<string>(type: "nvarchar(max)", nullable: false),
                PendingAction = table.Column<int>(type: "int", nullable: true),
                ActionDueOn = table.Column<DateOnly>(type: "date", nullable: true),
                Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_BuyingGroupMembers", x => new { x.GroupId, x.MemberId });
                table.ForeignKey(
                    name: "FK_BuyingGroupMembers_BuyingGroups_GroupId",
                    column: x => x.GroupId,
                    principalSchema: "catalogue",
                    principalTable: "BuyingGroups",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_BuyingGroupMembers_MemberId_PendingAction",
            schema: "catalogue",
            table: "BuyingGroupMembers",
            columns: new[] { "MemberId", "PendingAction" });

        migrationBuilder.CreateIndex(
            name: "IX_BuyingGroups_CategoryId",
            schema: "catalogue",
            table: "BuyingGroups",
            column: "CategoryId");

        migrationBuilder.CreateIndex(
            name: "IX_BuyingGroups_OrganiserId",
            schema: "catalogue",
            table: "BuyingGroups",
            column: "OrganiserId");

        migrationBuilder.CreateIndex(
            name: "IX_BuyingGroups_Status_Deadline_Id",
            schema: "catalogue",
            table: "BuyingGroups",
            columns: new[] { "Status", "Deadline", "Id" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "BuyingGroupMembers",
            schema: "catalogue");

        migrationBuilder.DropTable(
            name: "BuyingGroups",
            schema: "catalogue");
    }
}
