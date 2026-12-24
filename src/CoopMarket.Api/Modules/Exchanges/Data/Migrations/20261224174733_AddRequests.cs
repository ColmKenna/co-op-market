using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Exchanges.Data.Migrations;

/// <inheritdoc />
public partial class AddRequests : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(
            name: "exchanges");

        migrationBuilder.CreateTable(
            name: "OutgoingAlerts",
            schema: "exchanges",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                AlertId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                MemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Kind = table.Column<int>(type: "int", nullable: true),
                SubjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Title = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                ActorId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_OutgoingAlerts", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Requests",
            schema: "exchanges",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ListingId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ListingKind = table.Column<int>(type: "int", nullable: false),
                ListingTitle = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                SharerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                SeekerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Purpose = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                Timing = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                ExpiresAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                RemindAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                Status = table.Column<int>(type: "int", nullable: false),
                Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Requests", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Requests_ExpiresAtUtc",
            schema: "exchanges",
            table: "Requests",
            column: "ExpiresAtUtc",
            filter: "[Status] = 0");

        migrationBuilder.CreateIndex(
            name: "IX_Requests_ListingId_SeekerId",
            schema: "exchanges",
            table: "Requests",
            columns: new[] { "ListingId", "SeekerId" },
            unique: true,
            filter: "[Status] = 0");

        migrationBuilder.CreateIndex(
            name: "IX_Requests_SeekerId",
            schema: "exchanges",
            table: "Requests",
            column: "SeekerId");

        migrationBuilder.CreateIndex(
            name: "IX_Requests_SharerId",
            schema: "exchanges",
            table: "Requests",
            column: "SharerId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "OutgoingAlerts",
            schema: "exchanges");

        migrationBuilder.DropTable(
            name: "Requests",
            schema: "exchanges");
    }
}
