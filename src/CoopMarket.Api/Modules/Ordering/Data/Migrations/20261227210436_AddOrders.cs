using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Ordering.Data.Migrations;

/// <inheritdoc />
public partial class _20261227210436_AddOrders : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateSequence(
            name: "OrderNumbers",
            schema: "ordering",
            startValue: 10001L);

        migrationBuilder.CreateTable(
            name: "Orders",
            schema: "ordering",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Number = table.Column<long>(type: "bigint", nullable: false, defaultValueSql: "NEXT VALUE FOR [ordering].[OrderNumbers]"),
                CheckoutId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                BusinessId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                SellerRole = table.Column<int>(type: "int", nullable: false),
                BuyerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                BuyerRole = table.Column<int>(type: "int", nullable: false),
                Status = table.Column<int>(type: "int", nullable: false),
                PlacedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                Reference = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: true),
                WishedOn = table.Column<DateOnly>(type: "date", nullable: true),
                Term = table.Column<int>(type: "int", nullable: false),
                PricesIncludeVat = table.Column<bool>(type: "bit", nullable: false),
                Goods = table.Column<decimal>(type: "decimal(28,2)", precision: 28, scale: 2, nullable: false),
                DeliveryFee = table.Column<decimal>(type: "decimal(12,2)", precision: 12, scale: 2, nullable: false),
                Net = table.Column<decimal>(type: "decimal(28,2)", precision: 28, scale: 2, nullable: false),
                Vat = table.Column<decimal>(type: "decimal(28,2)", precision: 28, scale: 2, nullable: false),
                Total = table.Column<decimal>(type: "decimal(28,2)", precision: 28, scale: 2, nullable: false),
                BuyerLeftAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                SellerLeftAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                Buyer_AddressLine1 = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: true),
                Buyer_AddressLine2 = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: true),
                Buyer_Email = table.Column<string>(type: "nvarchar(254)", maxLength: 254, nullable: true),
                Buyer_Name = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                Buyer_Phone = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: true),
                Buyer_Postcode = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: true),
                Buyer_Town = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: true),
                Buyer_VatNumber = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                DeliverTo_County = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: true),
                DeliverTo_Line1 = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: true),
                DeliverTo_Line2 = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: true),
                DeliverTo_Name = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: true),
                DeliverTo_Phone = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: true),
                DeliverTo_Postcode = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: true),
                DeliverTo_Town = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: true),
                Seller_AddressLine1 = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: true),
                Seller_AddressLine2 = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: true),
                Seller_Email = table.Column<string>(type: "nvarchar(254)", maxLength: 254, nullable: true),
                Seller_Name = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                Seller_Phone = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: true),
                Seller_Postcode = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: true),
                Seller_Town = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: true),
                Seller_VatNumber = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Orders", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "OutgoingAlerts",
            schema: "ordering",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                AlertId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                MemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Kind = table.Column<int>(type: "int", nullable: true),
                SubjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Title = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                ActorId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_OutgoingAlerts", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "SavedAddresses",
            schema: "ordering",
            columns: table => new
            {
                MemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Role = table.Column<int>(type: "int", nullable: false),
                Name = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                Phone = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                Line1 = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: true),
                Line2 = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: true),
                Town = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: true),
                County = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: true),
                Postcode = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SavedAddresses", x => new { x.MemberId, x.Role });
            });

        migrationBuilder.CreateTable(
            name: "SellerLedgers",
            schema: "ordering",
            columns: table => new
            {
                BusinessId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                LastInvoice = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SellerLedgers", x => x.BusinessId);
            });

        migrationBuilder.CreateTable(
            name: "Invoices",
            schema: "ordering",
            columns: table => new
            {
                OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                BusinessId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                BuyerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Number = table.Column<int>(type: "int", nullable: false),
                IssuedOn = table.Column<DateOnly>(type: "date", nullable: false),
                DueOn = table.Column<DateOnly>(type: "date", nullable: false),
                Total = table.Column<decimal>(type: "decimal(28,2)", precision: 28, scale: 2, nullable: false),
                Status = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Invoices", x => x.OrderId);
                table.ForeignKey(
                    name: "FK_Invoices_Orders_OrderId",
                    column: x => x.OrderId,
                    principalSchema: "ordering",
                    principalTable: "Orders",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "OrderLines",
            schema: "ordering",
            columns: table => new
            {
                OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Position = table.Column<int>(type: "int", nullable: false),
                ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Name = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                Sku = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                Unit = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                Quantity = table.Column<int>(type: "int", nullable: false),
                UnitPrice = table.Column<decimal>(type: "decimal(12,2)", precision: 12, scale: 2, nullable: false),
                VatRate = table.Column<decimal>(type: "decimal(5,2)", precision: 5, scale: 2, nullable: true),
                Total = table.Column<decimal>(type: "decimal(28,2)", precision: 28, scale: 2, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_OrderLines", x => new { x.OrderId, x.Position });
                table.ForeignKey(
                    name: "FK_OrderLines_Orders_OrderId",
                    column: x => x.OrderId,
                    principalSchema: "ordering",
                    principalTable: "Orders",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "OrderVats",
            schema: "ordering",
            columns: table => new
            {
                OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Rate = table.Column<decimal>(type: "decimal(5,2)", precision: 5, scale: 2, nullable: false),
                Net = table.Column<decimal>(type: "decimal(28,2)", precision: 28, scale: 2, nullable: false),
                Amount = table.Column<decimal>(type: "decimal(28,2)", precision: 28, scale: 2, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_OrderVats", x => new { x.OrderId, x.Rate });
                table.ForeignKey(
                    name: "FK_OrderVats_Orders_OrderId",
                    column: x => x.OrderId,
                    principalSchema: "ordering",
                    principalTable: "Orders",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Invoices_BusinessId_BuyerId_Status",
            schema: "ordering",
            table: "Invoices",
            columns: new[] { "BusinessId", "BuyerId", "Status" });

        migrationBuilder.CreateIndex(
            name: "IX_Invoices_BusinessId_Number",
            schema: "ordering",
            table: "Invoices",
            columns: new[] { "BusinessId", "Number" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Orders_BusinessId_PlacedAtUtc",
            schema: "ordering",
            table: "Orders",
            columns: new[] { "BusinessId", "PlacedAtUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_Orders_BuyerId_CheckoutId_BusinessId",
            schema: "ordering",
            table: "Orders",
            columns: new[] { "BuyerId", "CheckoutId", "BusinessId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Orders_BuyerId_PlacedAtUtc",
            schema: "ordering",
            table: "Orders",
            columns: new[] { "BuyerId", "PlacedAtUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_Orders_BuyerLeftAtUtc",
            schema: "ordering",
            table: "Orders",
            column: "BuyerLeftAtUtc",
            filter: "[BuyerLeftAtUtc] IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_Orders_Number",
            schema: "ordering",
            table: "Orders",
            column: "Number",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Orders_SellerLeftAtUtc",
            schema: "ordering",
            table: "Orders",
            column: "SellerLeftAtUtc",
            filter: "[SellerLeftAtUtc] IS NOT NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "Invoices",
            schema: "ordering");

        migrationBuilder.DropTable(
            name: "OrderLines",
            schema: "ordering");

        migrationBuilder.DropTable(
            name: "OrderVats",
            schema: "ordering");

        migrationBuilder.DropTable(
            name: "OutgoingAlerts",
            schema: "ordering");

        migrationBuilder.DropTable(
            name: "SavedAddresses",
            schema: "ordering");

        migrationBuilder.DropTable(
            name: "SellerLedgers",
            schema: "ordering");

        migrationBuilder.DropTable(
            name: "Orders",
            schema: "ordering");

        migrationBuilder.DropSequence(
            name: "OrderNumbers",
            schema: "ordering");
    }
}
