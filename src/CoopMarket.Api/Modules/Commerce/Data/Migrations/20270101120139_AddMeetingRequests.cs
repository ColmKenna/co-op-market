using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Commerce.Data.Migrations;

/// <inheritdoc />
public partial class _20270101120139_AddMeetingRequests : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "MeetingRequests",
            schema: "commerce",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                SalespersonMemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                WholesalerBusinessId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                RetailerBusinessId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                RetailerMemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ProposedStartUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                DurationMinutes = table.Column<int>(type: "int", nullable: false),
                LocationType = table.Column<int>(type: "int", nullable: false),
                Agenda = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                Status = table.Column<int>(type: "int", nullable: false),
                RescheduleRoundCount = table.Column<int>(type: "int", nullable: false),
                ProposedByMemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                CancelReason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                DeclineReason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                ConfirmedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                CancelledAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                ExpiredAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_MeetingRequests", x => x.Id);
                table.CheckConstraint("CK_MeetingRequests_NotSelf", "[SalespersonMemberId] <> [RetailerMemberId]");
                table.CheckConstraint("CK_MeetingRequests_ValidDuration", "[DurationMinutes] BETWEEN 15 AND 240");
                table.CheckConstraint("CK_MeetingRequests_ValidLocation", "[LocationType] IN (1, 2)");
                table.CheckConstraint("CK_MeetingRequests_ValidStatus", "[Status] IN (1, 2, 3, 4, 5, 6)");
            });

        migrationBuilder.CreateTable(
            name: "MeetingProductReferences",
            schema: "commerce",
            columns: table => new
            {
                MeetingRequestId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Position = table.Column<int>(type: "int", nullable: false),
                ProductName = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                ImageId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                RetailerUnitPrice = table.Column<decimal>(type: "decimal(12,2)", precision: 12, scale: 2, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_MeetingProductReferences", x => new { x.MeetingRequestId, x.ProductId });
                table.ForeignKey(
                    name: "FK_MeetingProductReferences_MeetingRequests_MeetingRequestId",
                    column: x => x.MeetingRequestId,
                    principalSchema: "commerce",
                    principalTable: "MeetingRequests",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_MeetingRequests_RetailerMemberId_Status_ProposedStartUtc",
            schema: "commerce",
            table: "MeetingRequests",
            columns: new[] { "RetailerMemberId", "Status", "ProposedStartUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_MeetingRequests_SalespersonMemberId_Status_ProposedStartUtc",
            schema: "commerce",
            table: "MeetingRequests",
            columns: new[] { "SalespersonMemberId", "Status", "ProposedStartUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_MeetingRequests_Status_CreatedAtUtc",
            schema: "commerce",
            table: "MeetingRequests",
            columns: new[] { "Status", "CreatedAtUtc" },
            filter: "[Status] = 1");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "MeetingProductReferences",
            schema: "commerce");

        migrationBuilder.DropTable(
            name: "MeetingRequests",
            schema: "commerce");
    }
}
