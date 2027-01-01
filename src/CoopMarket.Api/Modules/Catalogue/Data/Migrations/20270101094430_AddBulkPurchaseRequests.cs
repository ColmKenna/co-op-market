using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Catalogue.Data.Migrations;

/// <inheritdoc />
public partial class _20270101094430_AddBulkPurchaseRequests : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<decimal>(
            name: "TargetPrice",
            schema: "catalogue",
            table: "BuyingGroups",
            type: "decimal(12,2)",
            precision: 12,
            scale: 2,
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "Quantity",
            schema: "catalogue",
            table: "BuyingGroupMembers",
            type: "int",
            nullable: false,
            defaultValue: 1);

        migrationBuilder.CreateTable(
            name: "BulkPurchaseRequests",
            schema: "catalogue",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                GroupId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                CombinedQuantity = table.Column<int>(type: "int", nullable: false),
                MemberCount = table.Column<int>(type: "int", nullable: false),
                Scope = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                TargetPrice = table.Column<decimal>(type: "decimal(12,2)", precision: 12, scale: 2, nullable: true),
                Round = table.Column<int>(type: "int", nullable: false),
                SentAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                ResponseDeadline = table.Column<DateOnly>(type: "date", nullable: false),
                DeadlineCheckedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                NoOffersPrompted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_BulkPurchaseRequests", x => x.Id);
                table.CheckConstraint("CK_BulkPurchaseRequests_Values", "[CombinedQuantity] >= 1 AND [MemberCount] >= 2 AND [Round] >= 1 AND ([TargetPrice] IS NULL OR [TargetPrice] > 0)");
                table.ForeignKey(
                    name: "FK_BulkPurchaseRequests_BuyingGroups_GroupId",
                    column: x => x.GroupId,
                    principalSchema: "catalogue",
                    principalTable: "BuyingGroups",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "BulkPurchaseRequestTargets",
            schema: "catalogue",
            columns: table => new
            {
                RequestId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                BusinessId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                SellerRole = table.Column<int>(type: "int", nullable: false),
                Status = table.Column<int>(type: "int", nullable: false),
                UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_BulkPurchaseRequestTargets", x => new { x.RequestId, x.BusinessId, x.SellerRole });
                table.ForeignKey(
                    name: "FK_BulkPurchaseRequestTargets_BulkPurchaseRequests_RequestId",
                    column: x => x.RequestId,
                    principalSchema: "catalogue",
                    principalTable: "BulkPurchaseRequests",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.AddCheckConstraint(
            name: "CK_BuyingGroups_TargetPrice",
            schema: "catalogue",
            table: "BuyingGroups",
            sql: "[TargetPrice] IS NULL OR [TargetPrice] > 0");

        migrationBuilder.AddCheckConstraint(
            name: "CK_BuyingGroupMembers_Quantity",
            schema: "catalogue",
            table: "BuyingGroupMembers",
            sql: "[Quantity] >= 1");

        migrationBuilder.CreateIndex(
            name: "IX_BulkPurchaseRequests_GroupId",
            schema: "catalogue",
            table: "BulkPurchaseRequests",
            column: "GroupId",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_BulkPurchaseRequests_ResponseDeadline_Id",
            schema: "catalogue",
            table: "BulkPurchaseRequests",
            columns: new[] { "ResponseDeadline", "Id" },
            filter: "[DeadlineCheckedAtUtc] IS NULL");

        migrationBuilder.CreateIndex(
            name: "IX_BulkPurchaseRequestTargets_BusinessId_SellerRole_Status",
            schema: "catalogue",
            table: "BulkPurchaseRequestTargets",
            columns: new[] { "BusinessId", "SellerRole", "Status" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "BulkPurchaseRequestTargets",
            schema: "catalogue");

        migrationBuilder.DropTable(
            name: "BulkPurchaseRequests",
            schema: "catalogue");

        migrationBuilder.DropCheckConstraint(
            name: "CK_BuyingGroups_TargetPrice",
            schema: "catalogue",
            table: "BuyingGroups");

        migrationBuilder.DropCheckConstraint(
            name: "CK_BuyingGroupMembers_Quantity",
            schema: "catalogue",
            table: "BuyingGroupMembers");

        migrationBuilder.DropColumn(
            name: "TargetPrice",
            schema: "catalogue",
            table: "BuyingGroups");

        migrationBuilder.DropColumn(
            name: "Quantity",
            schema: "catalogue",
            table: "BuyingGroupMembers");
    }
}
