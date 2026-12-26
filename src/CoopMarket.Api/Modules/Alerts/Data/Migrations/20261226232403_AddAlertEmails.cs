using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Alerts.Data.Migrations;

/// <inheritdoc />
public partial class _20261226232403_AddAlertEmails : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "EmailPreferences",
            schema: "alerts",
            columns: table => new
            {
                MemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                RequestsAndMessages = table.Column<bool>(type: "bit", nullable: false),
                LoansAndReturns = table.Column<bool>(type: "bit", nullable: false),
                ReviewsAndVouches = table.Column<bool>(type: "bit", nullable: false),
                ReportsAndClaims = table.Column<bool>(type: "bit", nullable: false),
                Business = table.Column<bool>(type: "bit", nullable: false),
                UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_EmailPreferences", x => x.MemberId);
            });

        migrationBuilder.CreateTable(
            name: "EmailQueue",
            schema: "alerts",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                AlertId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                MemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Kind = table.Column<int>(type: "int", nullable: false),
                SubjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Title = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                ActorId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                DueAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                Attempts = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_EmailQueue", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_EmailQueue_AlertId",
            schema: "alerts",
            table: "EmailQueue",
            column: "AlertId",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_EmailQueue_DueAtUtc",
            schema: "alerts",
            table: "EmailQueue",
            column: "DueAtUtc");

        migrationBuilder.CreateIndex(
            name: "IX_EmailQueue_MemberId",
            schema: "alerts",
            table: "EmailQueue",
            column: "MemberId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "EmailPreferences",
            schema: "alerts");

        migrationBuilder.DropTable(
            name: "EmailQueue",
            schema: "alerts");
    }
}
