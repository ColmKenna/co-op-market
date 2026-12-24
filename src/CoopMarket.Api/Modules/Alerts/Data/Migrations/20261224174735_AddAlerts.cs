using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Alerts.Data.Migrations;

/// <inheritdoc />
public partial class AddAlerts : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(
            name: "alerts");

        migrationBuilder.CreateTable(
            name: "Alerts",
            schema: "alerts",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                MemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Kind = table.Column<int>(type: "int", nullable: false),
                SubjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Title = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                ActorId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                IsUrgent = table.Column<bool>(type: "bit", nullable: false),
                IsSeen = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Alerts", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Alerts_MemberId_CreatedAtUtc",
            schema: "alerts",
            table: "Alerts",
            columns: new[] { "MemberId", "CreatedAtUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_Alerts_Unseen",
            schema: "alerts",
            table: "Alerts",
            column: "MemberId",
            filter: "[IsSeen] = 0");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "Alerts",
            schema: "alerts");
    }
}
