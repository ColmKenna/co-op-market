using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Commerce.Data.Migrations;

/// <inheritdoc />
public partial class _20270101162938_AddProductOutreachMessages : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ProductOutreachMessages",
            schema: "commerce",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                SalespersonMemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                WholesalerBusinessId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                RetailerBusinessId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                RetailerMemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ProductName = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                ImageId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                RetailerUnitPrice = table.Column<decimal>(type: "decimal(12,2)", precision: 12, scale: 2, nullable: true),
                Note = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                SentAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ProductOutreachMessages", x => x.Id);
                table.CheckConstraint("CK_ProductOutreachMessages_NotSelf", "[SalespersonMemberId] <> [RetailerMemberId]");
            });

        migrationBuilder.CreateIndex(
            name: "IX_ProductOutreachMessages_RetailerMemberId_SentAtUtc",
            schema: "commerce",
            table: "ProductOutreachMessages",
            columns: new[] { "RetailerMemberId", "SentAtUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_ProductOutreachMessages_SalespersonMemberId_SentAtUtc",
            schema: "commerce",
            table: "ProductOutreachMessages",
            columns: new[] { "SalespersonMemberId", "SentAtUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_ProductOutreachMessages_WholesalerBusinessId_SentAtUtc",
            schema: "commerce",
            table: "ProductOutreachMessages",
            columns: new[] { "WholesalerBusinessId", "SentAtUtc" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ProductOutreachMessages",
            schema: "commerce");
    }
}
