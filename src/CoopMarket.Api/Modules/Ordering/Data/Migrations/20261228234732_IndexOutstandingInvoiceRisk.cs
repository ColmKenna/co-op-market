using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Ordering.Data.Migrations;

/// <inheritdoc />
public partial class _20261228234732_IndexOutstandingInvoiceRisk : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_Invoices_BusinessId_BuyerId_LateAfter",
            schema: "ordering",
            table: "Invoices",
            columns: new[] { "BusinessId", "BuyerId", "LateAfter" },
            filter: "[Status] IN (0, 2, 4) AND [IsDisputed] = 0");

        migrationBuilder.CreateIndex(
            name: "IX_Invoices_LateAfter_BusinessId_BuyerId",
            schema: "ordering",
            table: "Invoices",
            columns: new[] { "LateAfter", "BusinessId", "BuyerId" },
            filter: "[Status] IN (0, 2, 4) AND [IsDisputed] = 0")
            .Annotation("SqlServer:Include", new[] { "OverdueAtUtc", "HoldSuggestedAtUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_BuyerAccounts_AtRiskSinceUtc",
            schema: "ordering",
            table: "BuyerAccounts",
            column: "AtRiskSinceUtc",
            filter: "[AtRiskSinceUtc] IS NOT NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Invoices_BusinessId_BuyerId_LateAfter",
            schema: "ordering",
            table: "Invoices");

        migrationBuilder.DropIndex(
            name: "IX_Invoices_LateAfter_BusinessId_BuyerId",
            schema: "ordering",
            table: "Invoices");

        migrationBuilder.DropIndex(
            name: "IX_BuyerAccounts_AtRiskSinceUtc",
            schema: "ordering",
            table: "BuyerAccounts");
    }
}
