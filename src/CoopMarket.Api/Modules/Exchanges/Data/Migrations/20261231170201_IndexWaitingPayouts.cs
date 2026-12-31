using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Exchanges.Data.Migrations;

/// <inheritdoc />
public partial class _20261231170201_IndexWaitingPayouts : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Exchanges_Payment_PaidAtUtc",
            schema: "exchanges",
            table: "Exchanges");

        migrationBuilder.CreateIndex(
            name: "IX_Exchanges_Payment_NextTransferAtUtc_Payment_PaidAtUtc",
            schema: "exchanges",
            table: "Exchanges",
            columns: new[] { "Payment_NextTransferAtUtc", "Payment_PaidAtUtc" },
            filter: "[Payment_PaidAtUtc] IS NOT NULL AND [Payment_TransferId] IS NULL AND [Status] IN (4, 5, 6)")
            .Annotation("SqlServer:Include", new[] { "Payment_TransferId", "Payment_NetCents", "Payment_RefundCents", "Payment_PlatformRefundCents" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Exchanges_Payment_NextTransferAtUtc_Payment_PaidAtUtc",
            schema: "exchanges",
            table: "Exchanges");

        migrationBuilder.CreateIndex(
            name: "IX_Exchanges_Payment_PaidAtUtc",
            schema: "exchanges",
            table: "Exchanges",
            column: "Payment_PaidAtUtc",
            filter: "[Payment_PaidAtUtc] IS NOT NULL AND [Payment_TransferId] IS NULL");
    }
}
