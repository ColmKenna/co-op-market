using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Catalogue.Data.Migrations;

/// <inheritdoc />
public partial class _20270101113507_AddGroupOrderFulfilment : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "GroupOrders",
            schema: "catalogue",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                GroupId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                RequestId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                BusinessId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                SellerRole = table.Column<int>(type: "int", nullable: false),
                Status = table.Column<int>(type: "int", nullable: false),
                TotalQuantity = table.Column<int>(type: "int", nullable: false),
                UnitPrice = table.Column<decimal>(type: "decimal(12,2)", precision: 12, scale: 2, nullable: false),
                TotalAmount = table.Column<decimal>(type: "decimal(12,2)", precision: 12, scale: 2, nullable: false),
                CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                ProcessingAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                DispatchedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                DeliveredAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                CompletedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                DisputeWindowEndsOn = table.Column<DateOnly>(type: "date", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_GroupOrders", x => x.Id);
                table.CheckConstraint("CK_GroupOrders_Values", "[TotalQuantity] >= 1 AND [UnitPrice] > 0 AND [TotalAmount] >= 0");
                table.ForeignKey(
                    name: "FK_GroupOrders_BulkPurchaseRequests_RequestId",
                    column: x => x.RequestId,
                    principalSchema: "catalogue",
                    principalTable: "BulkPurchaseRequests",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_GroupOrders_BuyingGroups_GroupId",
                    column: x => x.GroupId,
                    principalSchema: "catalogue",
                    principalTable: "BuyingGroups",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "GroupOrderManifests",
            schema: "catalogue",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                GroupOrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                MemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Quantity = table.Column<int>(type: "int", nullable: false),
                TotalAmount = table.Column<decimal>(type: "decimal(12,2)", precision: 12, scale: 2, nullable: false),
                RecipientName = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                Phone = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                AddressLine1 = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                AddressLine2 = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: true),
                Town = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                County = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                Postcode = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                PaymentInvoiceReference = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                EstimatedDeliveryDate = table.Column<DateOnly>(type: "date", nullable: true),
                TrackingReference = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: true),
                DispatchedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                ReceiptConfirmedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                DisputeReason = table.Column<int>(type: "int", nullable: true),
                DisputeNotes = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                DisputedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_GroupOrderManifests", x => x.Id);
                table.ForeignKey(
                    name: "FK_GroupOrderManifests_GroupOrders_GroupOrderId",
                    column: x => x.GroupOrderId,
                    principalSchema: "catalogue",
                    principalTable: "GroupOrders",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_GroupOrderManifests_GroupOrderId_MemberId",
            schema: "catalogue",
            table: "GroupOrderManifests",
            columns: new[] { "GroupOrderId", "MemberId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_GroupOrderManifests_MemberId",
            schema: "catalogue",
            table: "GroupOrderManifests",
            column: "MemberId");

        migrationBuilder.CreateIndex(
            name: "IX_GroupOrders_BusinessId_SellerRole_Status",
            schema: "catalogue",
            table: "GroupOrders",
            columns: new[] { "BusinessId", "SellerRole", "Status" });

        migrationBuilder.CreateIndex(
            name: "IX_GroupOrders_GroupId",
            schema: "catalogue",
            table: "GroupOrders",
            column: "GroupId");

        migrationBuilder.CreateIndex(
            name: "IX_GroupOrders_RequestId",
            schema: "catalogue",
            table: "GroupOrders",
            column: "RequestId",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_GroupOrders_Status_DisputeWindowEndsOn_Id",
            schema: "catalogue",
            table: "GroupOrders",
            columns: new[] { "Status", "DisputeWindowEndsOn", "Id" },
            filter: "[Status] = 3");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "GroupOrderManifests",
            schema: "catalogue");

        migrationBuilder.DropTable(
            name: "GroupOrders",
            schema: "catalogue");
    }
}
