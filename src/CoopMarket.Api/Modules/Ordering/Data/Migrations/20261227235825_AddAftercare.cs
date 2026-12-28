using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Ordering.Data.Migrations;

/// <inheritdoc />
public partial class _20261227235825_AddAftercare : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Invoices_Status_DueOn",
            schema: "ordering",
            table: "Invoices");

        migrationBuilder.AddColumn<DateOnly>(
            name: "DeliveredOn",
            schema: "ordering",
            table: "Orders",
            type: "date",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "IsFinalSale",
            schema: "ordering",
            table: "OrderLines",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<Guid>(
            name: "WithdrawalId",
            schema: "ordering",
            table: "OrderLines",
            type: "uniqueidentifier",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "IsDisputed",
            schema: "ordering",
            table: "Invoices",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<DateOnly>(
            name: "LateAfter",
            schema: "ordering",
            table: "Invoices",
            type: "date",
            nullable: false,
            defaultValue: new DateOnly(1, 1, 1));

        migrationBuilder.AddColumn<Guid>(
            name: "WithdrawalId",
            schema: "ordering",
            table: "DocumentEmails",
            type: "uniqueidentifier",
            nullable: true);

        migrationBuilder.Sql("UPDATE [ordering].[Invoices] SET [LateAfter] = [DueOn]");

        // 3 is Delivered. SQL Server's "GMT Standard Time" also has summer time, and is the time in Ireland.
        migrationBuilder.Sql(
            """
            UPDATE [order]
            SET [DeliveredOn] = CAST([step].[AtUtc] AT TIME ZONE 'GMT Standard Time' AS date)
            FROM [ordering].[Orders] AS [order]
            JOIN [ordering].[OrderSteps] AS [step] ON [step].[OrderId] = [order].[Id] AND [step].[Status] = 3
            """);

        migrationBuilder.CreateTable(
            name: "Disputes",
            schema: "ordering",
            columns: table => new
            {
                OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OpenedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                LastMessageAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                WarnedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                ClosedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                IsClosedByBuyer = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Disputes", x => x.OrderId);
                table.ForeignKey(
                    name: "FK_Disputes_Orders_OrderId",
                    column: x => x.OrderId,
                    principalSchema: "ordering",
                    principalTable: "Orders",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "Withdrawals",
            schema: "ordering",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                AtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Withdrawals", x => new { x.OrderId, x.Id });
                table.ForeignKey(
                    name: "FK_Withdrawals_Orders_OrderId",
                    column: x => x.OrderId,
                    principalSchema: "ordering",
                    principalTable: "Orders",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "DisputeMessages",
            schema: "ordering",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                IsFromBuyer = table.Column<bool>(type: "bit", nullable: false),
                Text = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: false),
                SentAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DisputeMessages", x => new { x.OrderId, x.Id });
                table.ForeignKey(
                    name: "FK_DisputeMessages_Disputes_OrderId",
                    column: x => x.OrderId,
                    principalSchema: "ordering",
                    principalTable: "Disputes",
                    principalColumn: "OrderId",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Orders_Status_DeliveredOn",
            schema: "ordering",
            table: "Orders",
            columns: new[] { "Status", "DeliveredOn" });

        migrationBuilder.CreateIndex(
            name: "IX_Invoices_Status_LateAfter",
            schema: "ordering",
            table: "Invoices",
            columns: new[] { "Status", "LateAfter" });

        migrationBuilder.CreateIndex(
            name: "IX_Disputes_LastMessageAtUtc",
            schema: "ordering",
            table: "Disputes",
            column: "LastMessageAtUtc",
            filter: "[ClosedAtUtc] IS NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "DisputeMessages",
            schema: "ordering");

        migrationBuilder.DropTable(
            name: "Withdrawals",
            schema: "ordering");

        migrationBuilder.DropTable(
            name: "Disputes",
            schema: "ordering");

        migrationBuilder.DropIndex(
            name: "IX_Orders_Status_DeliveredOn",
            schema: "ordering",
            table: "Orders");

        migrationBuilder.DropIndex(
            name: "IX_Invoices_Status_LateAfter",
            schema: "ordering",
            table: "Invoices");

        migrationBuilder.DropColumn(
            name: "DeliveredOn",
            schema: "ordering",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "IsFinalSale",
            schema: "ordering",
            table: "OrderLines");

        migrationBuilder.DropColumn(
            name: "WithdrawalId",
            schema: "ordering",
            table: "OrderLines");

        migrationBuilder.DropColumn(
            name: "IsDisputed",
            schema: "ordering",
            table: "Invoices");

        migrationBuilder.DropColumn(
            name: "LateAfter",
            schema: "ordering",
            table: "Invoices");

        migrationBuilder.DropColumn(
            name: "WithdrawalId",
            schema: "ordering",
            table: "DocumentEmails");

        migrationBuilder.CreateIndex(
            name: "IX_Invoices_Status_DueOn",
            schema: "ordering",
            table: "Invoices",
            columns: new[] { "Status", "DueOn" });
    }
}
