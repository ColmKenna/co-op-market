using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Catalogue.Data.Migrations;

/// <inheritdoc />
public partial class _20270101100837_AddSellerGroupOffers : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "DeclineReason",
            schema: "catalogue",
            table: "BulkPurchaseRequestTargets",
            type: "nvarchar(500)",
            maxLength: 500,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "SellerGroupOffers",
            schema: "catalogue",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                RequestId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                GroupId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                BusinessId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                SellerRole = table.Column<int>(type: "int", nullable: false),
                UnitPrice = table.Column<decimal>(type: "decimal(12,2)", precision: 12, scale: 2, nullable: false),
                MinQuantity = table.Column<int>(type: "int", nullable: false),
                MaxQuantity = table.Column<int>(type: "int", nullable: false),
                DeliveryTimeline = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                ExpiryDate = table.Column<DateOnly>(type: "date", nullable: false),
                Notes = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                SubmittedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                Revision = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SellerGroupOffers", x => x.Id);
                table.CheckConstraint("CK_SellerGroupOffers_Values", "[UnitPrice] > 0 AND [MinQuantity] >= 1 AND [MaxQuantity] >= [MinQuantity] AND [Revision] >= 1");
                table.ForeignKey(
                    name: "FK_SellerGroupOffers_BulkPurchaseRequests_RequestId",
                    column: x => x.RequestId,
                    principalSchema: "catalogue",
                    principalTable: "BulkPurchaseRequests",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_SellerGroupOffers_GroupId",
            schema: "catalogue",
            table: "SellerGroupOffers",
            column: "GroupId");

        migrationBuilder.CreateIndex(
            name: "IX_SellerGroupOffers_RequestId_BusinessId_SellerRole",
            schema: "catalogue",
            table: "SellerGroupOffers",
            columns: new[] { "RequestId", "BusinessId", "SellerRole" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "SellerGroupOffers",
            schema: "catalogue");

        migrationBuilder.DropColumn(
            name: "DeclineReason",
            schema: "catalogue",
            table: "BulkPurchaseRequestTargets");
    }
}
