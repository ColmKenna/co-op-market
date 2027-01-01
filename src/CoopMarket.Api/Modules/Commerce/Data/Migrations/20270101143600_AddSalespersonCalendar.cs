using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Commerce.Data.Migrations;

/// <inheritdoc />
public partial class _20270101143600_AddSalespersonCalendar : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "SalespersonCalendarEntries",
            schema: "commerce",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                SalespersonMemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Kind = table.Column<int>(type: "int", nullable: false),
                Title = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                Notes = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                StartUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                DurationMinutes = table.Column<int>(type: "int", nullable: false),
                WholesalerBusinessId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                RelatedMeetingId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                Region = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: true),
                IsCompleted = table.Column<bool>(type: "bit", nullable: false),
                CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SalespersonCalendarEntries", x => x.Id);
                table.CheckConstraint("CK_SalespersonCalendarEntries_ValidDuration", "[DurationMinutes] BETWEEN 15 AND 720");
                table.CheckConstraint("CK_SalespersonCalendarEntries_ValidKind", "[Kind] IN (1, 2)");
            });

        migrationBuilder.CreateIndex(
            name: "IX_SalespersonCalendarEntries_SalespersonMemberId_StartUtc",
            schema: "commerce",
            table: "SalespersonCalendarEntries",
            columns: new[] { "SalespersonMemberId", "StartUtc" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "SalespersonCalendarEntries",
            schema: "commerce");
    }
}
