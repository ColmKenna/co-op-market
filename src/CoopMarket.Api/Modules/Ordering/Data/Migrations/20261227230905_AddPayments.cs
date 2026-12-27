using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Ordering.Data.Migrations;

/// <inheritdoc />
public partial class _20261227230905_AddPayments : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "LastCreditNote",
            schema: "ordering",
            table: "SellerLedgers",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<decimal>(
            name: "Credited",
            schema: "ordering",
            table: "Invoices",
            type: "decimal(28,2)",
            precision: 28,
            scale: 2,
            nullable: false,
            defaultValue: 0m);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "OverdueAtUtc",
            schema: "ordering",
            table: "Invoices",
            type: "datetimeoffset",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "HoldSuggestedAtUtc",
            schema: "ordering",
            table: "Invoices",
            type: "datetimeoffset",
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "Paid",
            schema: "ordering",
            table: "Invoices",
            type: "decimal(28,2)",
            precision: 28,
            scale: 2,
            nullable: false,
            defaultValue: 0m);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "AtRiskSinceUtc",
            schema: "ordering",
            table: "BuyerAccounts",
            type: "datetimeoffset",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "CreditNotes",
            schema: "ordering",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                BusinessId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Number = table.Column<int>(type: "int", nullable: false),
                IssuedOn = table.Column<DateOnly>(type: "date", nullable: false),
                Total = table.Column<decimal>(type: "decimal(28,2)", precision: 28, scale: 2, nullable: false),
                Reason = table.Column<string>(type: "nvarchar(600)", maxLength: 600, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CreditNotes", x => new { x.OrderId, x.Id });
                table.CheckConstraint("CK_CreditNotes_Total", "[Total] > 0");
                table.ForeignKey(
                    name: "FK_CreditNotes_Orders_OrderId",
                    column: x => x.OrderId,
                    principalSchema: "ordering",
                    principalTable: "Orders",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "DocumentEmails",
            schema: "ordering",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Kind = table.Column<int>(type: "int", nullable: false),
                CreditNoteId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                DueAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                Attempts = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DocumentEmails", x => x.Id);
                table.ForeignKey(
                    name: "FK_DocumentEmails_Orders_OrderId",
                    column: x => x.OrderId,
                    principalSchema: "ordering",
                    principalTable: "Orders",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "Payments",
            schema: "ordering",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Amount = table.Column<decimal>(type: "decimal(28,2)", precision: 28, scale: 2, nullable: false),
                PaidOn = table.Column<DateOnly>(type: "date", nullable: false),
                Method = table.Column<int>(type: "int", nullable: false),
                Reference = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: true),
                Notes = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                RecordedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                UndoneAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                UndoReason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Payments", x => new { x.OrderId, x.Id });
                table.CheckConstraint("CK_Payments_Amount", "[Amount] > 0");
                table.ForeignKey(
                    name: "FK_Payments_Orders_OrderId",
                    column: x => x.OrderId,
                    principalSchema: "ordering",
                    principalTable: "Orders",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "CreditNoteVats",
            schema: "ordering",
            columns: table => new
            {
                OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                CreditNoteId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Rate = table.Column<decimal>(type: "decimal(5,2)", precision: 5, scale: 2, nullable: false),
                Net = table.Column<decimal>(type: "decimal(28,2)", precision: 28, scale: 2, nullable: false),
                Amount = table.Column<decimal>(type: "decimal(28,2)", precision: 28, scale: 2, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CreditNoteVats", x => new { x.OrderId, x.CreditNoteId, x.Rate });
                table.ForeignKey(
                    name: "FK_CreditNoteVats_CreditNotes_OrderId_CreditNoteId",
                    columns: x => new { x.OrderId, x.CreditNoteId },
                    principalSchema: "ordering",
                    principalTable: "CreditNotes",
                    principalColumns: new[] { "OrderId", "Id" },
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Invoices_Status_DueOn",
            schema: "ordering",
            table: "Invoices",
            columns: new[] { "Status", "DueOn" });

        migrationBuilder.CreateIndex(
            name: "IX_CreditNotes_BusinessId_Number",
            schema: "ordering",
            table: "CreditNotes",
            columns: new[] { "BusinessId", "Number" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_DocumentEmails_DueAtUtc",
            schema: "ordering",
            table: "DocumentEmails",
            column: "DueAtUtc");

        migrationBuilder.CreateIndex(
            name: "IX_DocumentEmails_OrderId",
            schema: "ordering",
            table: "DocumentEmails",
            column: "OrderId");

        // Invoices that still wait for their email keep waiting.
        migrationBuilder.Sql(
            """
            INSERT INTO [ordering].[DocumentEmails] ([Id], [OrderId], [Kind], [DueAtUtc], [Attempts])
            SELECT NEWID(), [OrderId], 0, [EmailDueAtUtc], [EmailAttempts]
            FROM [ordering].[Invoices]
            WHERE [EmailDueAtUtc] IS NOT NULL
            """);

        migrationBuilder.DropIndex(
            name: "IX_Invoices_EmailDueAtUtc",
            schema: "ordering",
            table: "Invoices");

        migrationBuilder.DropColumn(
            name: "EmailAttempts",
            schema: "ordering",
            table: "Invoices");

        migrationBuilder.DropColumn(
            name: "EmailDueAtUtc",
            schema: "ordering",
            table: "Invoices");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "CreditNoteVats",
            schema: "ordering");

        migrationBuilder.DropTable(
            name: "DocumentEmails",
            schema: "ordering");

        migrationBuilder.DropTable(
            name: "Payments",
            schema: "ordering");

        migrationBuilder.DropTable(
            name: "CreditNotes",
            schema: "ordering");

        migrationBuilder.DropIndex(
            name: "IX_Invoices_Status_DueOn",
            schema: "ordering",
            table: "Invoices");

        migrationBuilder.DropColumn(
            name: "LastCreditNote",
            schema: "ordering",
            table: "SellerLedgers");

        migrationBuilder.DropColumn(
            name: "Credited",
            schema: "ordering",
            table: "Invoices");

        migrationBuilder.DropColumn(
            name: "HoldSuggestedAtUtc",
            schema: "ordering",
            table: "Invoices");

        migrationBuilder.DropColumn(
            name: "Paid",
            schema: "ordering",
            table: "Invoices");

        migrationBuilder.DropColumn(
            name: "AtRiskSinceUtc",
            schema: "ordering",
            table: "BuyerAccounts");

        migrationBuilder.DropColumn(
            name: "OverdueAtUtc",
            schema: "ordering",
            table: "Invoices");

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "EmailDueAtUtc",
            schema: "ordering",
            table: "Invoices",
            type: "datetimeoffset",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "EmailAttempts",
            schema: "ordering",
            table: "Invoices",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.CreateIndex(
            name: "IX_Invoices_EmailDueAtUtc",
            schema: "ordering",
            table: "Invoices",
            column: "EmailDueAtUtc",
            filter: "[EmailDueAtUtc] IS NOT NULL");
    }
}
