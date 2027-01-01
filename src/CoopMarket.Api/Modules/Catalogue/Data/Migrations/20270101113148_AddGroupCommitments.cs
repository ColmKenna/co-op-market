using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Catalogue.Data.Migrations;

/// <inheritdoc />
public partial class _20270101113148_AddGroupCommitments : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "CommitmentDeadlineUtc",
            schema: "catalogue",
            table: "BulkPurchaseRequests",
            type: "datetimeoffset",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "CommitmentFinalisedAtUtc",
            schema: "catalogue",
            table: "BulkPurchaseRequests",
            type: "datetimeoffset",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "CommitmentOpensAtUtc",
            schema: "catalogue",
            table: "BulkPurchaseRequests",
            type: "datetimeoffset",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "GroupShortfallDecision",
            schema: "catalogue",
            table: "BulkPurchaseRequests",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<bool>(
            name: "MoqShortfallDetected",
            schema: "catalogue",
            table: "BulkPurchaseRequests",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<int>(
            name: "SellerShortfallDecision",
            schema: "catalogue",
            table: "BulkPurchaseRequests",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.CreateTable(
            name: "BuyingGroupCommitments",
            schema: "catalogue",
            columns: table => new
            {
                RequestId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                MemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Status = table.Column<int>(type: "int", nullable: false),
                Quantity = table.Column<int>(type: "int", nullable: false),
                UnitPrice = table.Column<decimal>(type: "decimal(12,2)", precision: 12, scale: 2, nullable: false),
                TotalAmount = table.Column<decimal>(type: "decimal(12,2)", precision: 12, scale: 2, nullable: false),
                RecipientName = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: true),
                Phone = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: true),
                AddressLine1 = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: true),
                AddressLine2 = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: true),
                Town = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: true),
                County = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: true),
                Postcode = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                PaymentInvoiceReference = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                ConfirmedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                ExcludedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_BuyingGroupCommitments", x => new { x.RequestId, x.MemberId });
                table.CheckConstraint("CK_BuyingGroupCommitments_Values", "[Quantity] >= 1 AND [UnitPrice] > 0 AND [TotalAmount] >= 0");
                table.ForeignKey(
                    name: "FK_BuyingGroupCommitments_BulkPurchaseRequests_RequestId",
                    column: x => x.RequestId,
                    principalSchema: "catalogue",
                    principalTable: "BulkPurchaseRequests",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_BulkPurchaseRequests_CommitmentDeadlineUtc_Id",
            schema: "catalogue",
            table: "BulkPurchaseRequests",
            columns: new[] { "CommitmentDeadlineUtc", "Id" },
            filter: "[CommitmentFinalisedAtUtc] IS NULL AND [CommitmentDeadlineUtc] IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_BuyingGroupCommitments_MemberId_Status",
            schema: "catalogue",
            table: "BuyingGroupCommitments",
            columns: new[] { "MemberId", "Status" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "BuyingGroupCommitments",
            schema: "catalogue");

        migrationBuilder.DropIndex(
            name: "IX_BulkPurchaseRequests_CommitmentDeadlineUtc_Id",
            schema: "catalogue",
            table: "BulkPurchaseRequests");

        migrationBuilder.DropColumn(
            name: "CommitmentDeadlineUtc",
            schema: "catalogue",
            table: "BulkPurchaseRequests");

        migrationBuilder.DropColumn(
            name: "CommitmentFinalisedAtUtc",
            schema: "catalogue",
            table: "BulkPurchaseRequests");

        migrationBuilder.DropColumn(
            name: "CommitmentOpensAtUtc",
            schema: "catalogue",
            table: "BulkPurchaseRequests");

        migrationBuilder.DropColumn(
            name: "GroupShortfallDecision",
            schema: "catalogue",
            table: "BulkPurchaseRequests");

        migrationBuilder.DropColumn(
            name: "MoqShortfallDetected",
            schema: "catalogue",
            table: "BulkPurchaseRequests");

        migrationBuilder.DropColumn(
            name: "SellerShortfallDecision",
            schema: "catalogue",
            table: "BulkPurchaseRequests");
    }
}
