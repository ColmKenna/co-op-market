using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Ordering.Data.Migrations;

/// <inheritdoc />
public partial class _20261228013720_AddRatings : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Ratings",
            schema: "ordering",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                IsByBuyer = table.Column<bool>(type: "bit", nullable: false),
                AuthorId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                BusinessId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                SellerRole = table.Column<int>(type: "int", nullable: false),
                BuyerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                BuyerRole = table.Column<int>(type: "int", nullable: false),
                Month = table.Column<DateOnly>(type: "date", nullable: false),
                Stars = table.Column<int>(type: "int", nullable: false),
                Text = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                Topics = table.Column<string>(type: "nvarchar(max)", nullable: false),
                CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                RemovedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Ratings", x => x.Id);
                table.CheckConstraint("CK_Ratings_Stars", "[Stars] BETWEEN 1 AND 5");
                table.ForeignKey(
                    name: "FK_Ratings_Orders_OrderId",
                    column: x => x.OrderId,
                    principalSchema: "ordering",
                    principalTable: "Orders",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Ratings_AuthorId",
            schema: "ordering",
            table: "Ratings",
            column: "AuthorId");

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

        migrationBuilder.CreateIndex(
            name: "IX_Ratings_OrderId_IsByBuyer",
            schema: "ordering",
            table: "Ratings",
            columns: new[] { "OrderId", "IsByBuyer" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "Ratings",
            schema: "ordering");
    }
}
