using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Ordering.Data.Migrations;

/// <inheritdoc />
public partial class _20261229181516_IndexCreditDashboardAndRatingPages : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Ratings_BusinessId_SellerRole_Month",
            schema: "ordering",
            table: "Ratings");

        migrationBuilder.DropIndex(
            name: "IX_Ratings_BuyerId_Month",
            schema: "ordering",
            table: "Ratings");

        migrationBuilder.CreateIndex(
            name: "IX_Ratings_BusinessId_SellerRole_Month_Id",
            schema: "ordering",
            table: "Ratings",
            columns: new[] { "BusinessId", "SellerRole", "Month", "Id" },
            descending: new[] { false, false, true, false },
            filter: "[IsByBuyer] = 1 AND [RemovedAtUtc] IS NULL")
            .Annotation("SqlServer:Include", new[] { "Stars" });

        migrationBuilder.CreateIndex(
            name: "IX_Ratings_BuyerId_Month_Id",
            schema: "ordering",
            table: "Ratings",
            columns: new[] { "BuyerId", "Month", "Id" },
            descending: new[] { false, true, false },
            filter: "[IsByBuyer] = 0 AND [RemovedAtUtc] IS NULL")
            .Annotation("SqlServer:Include", new[] { "Stars" });

        migrationBuilder.CreateIndex(
            name: "IX_Orders_BusinessId_Status_PlacedAtUtc_Number",
            schema: "ordering",
            table: "Orders",
            columns: new[] { "BusinessId", "Status", "PlacedAtUtc", "Number" });

        migrationBuilder.CreateIndex(
            name: "IX_Orders_BuyerId_Status_PlacedAtUtc_Number",
            schema: "ordering",
            table: "Orders",
            columns: new[] { "BuyerId", "Status", "PlacedAtUtc", "Number" });

        migrationBuilder.CreateIndex(
            name: "IX_DisputeMessages_OrderId_SentAtUtc",
            schema: "ordering",
            table: "DisputeMessages",
            columns: new[] { "OrderId", "SentAtUtc" })
            .Annotation("SqlServer:Include", new[] { "IsFromBuyer" });

        migrationBuilder.CreateIndex(
            name: "IX_BuyerAccounts_BusinessId_CreatedAtUtc_BuyerId",
            schema: "ordering",
            table: "BuyerAccounts",
            columns: new[] { "BusinessId", "CreatedAtUtc", "BuyerId" },
            descending: new[] { false, true, false });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Ratings_BusinessId_SellerRole_Month_Id",
            schema: "ordering",
            table: "Ratings");

        migrationBuilder.DropIndex(
            name: "IX_Ratings_BuyerId_Month_Id",
            schema: "ordering",
            table: "Ratings");

        migrationBuilder.DropIndex(
            name: "IX_Orders_BusinessId_Status_PlacedAtUtc_Number",
            schema: "ordering",
            table: "Orders");

        migrationBuilder.DropIndex(
            name: "IX_Orders_BuyerId_Status_PlacedAtUtc_Number",
            schema: "ordering",
            table: "Orders");

        migrationBuilder.DropIndex(
            name: "IX_DisputeMessages_OrderId_SentAtUtc",
            schema: "ordering",
            table: "DisputeMessages");

        migrationBuilder.DropIndex(
            name: "IX_BuyerAccounts_BusinessId_CreatedAtUtc_BuyerId",
            schema: "ordering",
            table: "BuyerAccounts");

        migrationBuilder.CreateIndex(
            name: "IX_Ratings_BusinessId_SellerRole_Month",
            schema: "ordering",
            table: "Ratings",
            columns: new[] { "BusinessId", "SellerRole", "Month" },
            filter: "[IsByBuyer] = 1 AND [RemovedAtUtc] IS NULL")
            .Annotation("SqlServer:Include", new[] { "Stars" });

        migrationBuilder.CreateIndex(
            name: "IX_Ratings_BuyerId_Month",
            schema: "ordering",
            table: "Ratings",
            columns: new[] { "BuyerId", "Month" },
            filter: "[IsByBuyer] = 0 AND [RemovedAtUtc] IS NULL")
            .Annotation("SqlServer:Include", new[] { "Stars" });
    }
}
