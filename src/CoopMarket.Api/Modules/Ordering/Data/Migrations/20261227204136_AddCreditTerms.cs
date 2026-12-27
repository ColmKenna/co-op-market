using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Ordering.Data.Migrations;

/// <inheritdoc />
public partial class _20261227204136_AddCreditTerms : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "BuyerAccounts",
            schema: "ordering",
            columns: table => new
            {
                BusinessId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                BuyerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                Term = table.Column<int>(type: "int", nullable: true),
                LimitChoice = table.Column<int>(type: "int", nullable: false),
                CreditLimit = table.Column<decimal>(type: "decimal(12,2)", precision: 12, scale: 2, nullable: true),
                Status = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_BuyerAccounts", x => new { x.BusinessId, x.BuyerId });
                table.CheckConstraint("CK_BuyerAccounts_Limit", "([LimitChoice] = 2 AND [CreditLimit] >= 0) OR ([LimitChoice] <> 2 AND [CreditLimit] IS NULL)");
            });

        migrationBuilder.CreateTable(
            name: "CreditSettings",
            schema: "ordering",
            columns: table => new
            {
                BusinessId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                BusinessTerm = table.Column<int>(type: "int", nullable: false),
                PrivateTerm = table.Column<int>(type: "int", nullable: false),
                CreditLimit = table.Column<decimal>(type: "decimal(12,2)", precision: 12, scale: 2, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CreditSettings", x => x.BusinessId);
            });

        migrationBuilder.CreateIndex(
            name: "IX_BuyerAccounts_BuyerId",
            schema: "ordering",
            table: "BuyerAccounts",
            column: "BuyerId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "BuyerAccounts",
            schema: "ordering");

        migrationBuilder.DropTable(
            name: "CreditSettings",
            schema: "ordering");
    }
}
