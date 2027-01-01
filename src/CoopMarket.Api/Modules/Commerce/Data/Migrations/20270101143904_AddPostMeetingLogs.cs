using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Commerce.Data.Migrations;

/// <inheritdoc />
public partial class _20270101143904_AddPostMeetingLogs : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "CK_MeetingRequests_ValidStatus",
            schema: "commerce",
            table: "MeetingRequests");

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "AwaitingLogSinceUtc",
            schema: "commerce",
            table: "MeetingRequests",
            type: "datetimeoffset",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "LogReminderSentAtUtc",
            schema: "commerce",
            table: "MeetingRequests",
            type: "datetimeoffset",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "PostMeetingLogs",
            schema: "commerce",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                MeetingRequestId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                WholesalerBusinessId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                RetailerBusinessId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                SalespersonMemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                AttendanceOutcome = table.Column<int>(type: "int", nullable: false),
                OverallResult = table.Column<int>(type: "int", nullable: false),
                Notes = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: true),
                OrderPlaced = table.Column<bool>(type: "bit", nullable: false),
                ProductsDiscussedJson = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: true),
                CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                ReadOnlyAfterUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PostMeetingLogs", x => x.Id);
                table.CheckConstraint("CK_PostMeetingLogs_ValidAttendance", "[AttendanceOutcome] IN (1, 2, 3)");
                table.CheckConstraint("CK_PostMeetingLogs_ValidResult", "[OverallResult] IN (1, 2, 3)");
                table.ForeignKey(
                    name: "FK_PostMeetingLogs_MeetingRequests_MeetingRequestId",
                    column: x => x.MeetingRequestId,
                    principalSchema: "commerce",
                    principalTable: "MeetingRequests",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "SalesOpportunities",
            schema: "commerce",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                SalespersonMemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                WholesalerBusinessId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                RetailerBusinessId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Stage = table.Column<int>(type: "int", nullable: false),
                LastActivityAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SalesOpportunities", x => x.Id);
                table.CheckConstraint("CK_SalesOpportunities_ValidStage", "[Stage] IN (1, 2, 3, 4, 5, 6, 7)");
            });

        migrationBuilder.CreateTable(
            name: "PostMeetingLogEdits",
            schema: "commerce",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                PostMeetingLogId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                EditedByMemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                EditedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                ChangedFields = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                PreviousAttendanceOutcome = table.Column<int>(type: "int", nullable: false),
                PreviousOverallResult = table.Column<int>(type: "int", nullable: false),
                PreviousNotes = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: true),
                PreviousOrderPlaced = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PostMeetingLogEdits", x => x.Id);
                table.ForeignKey(
                    name: "FK_PostMeetingLogEdits_PostMeetingLogs_PostMeetingLogId",
                    column: x => x.PostMeetingLogId,
                    principalSchema: "commerce",
                    principalTable: "PostMeetingLogs",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.AddCheckConstraint(
            name: "CK_MeetingRequests_ValidStatus",
            schema: "commerce",
            table: "MeetingRequests",
            sql: "[Status] IN (1, 2, 3, 4, 5, 6, 7, 8)");

        migrationBuilder.CreateIndex(
            name: "IX_PostMeetingLogEdits_PostMeetingLogId_EditedAtUtc",
            schema: "commerce",
            table: "PostMeetingLogEdits",
            columns: new[] { "PostMeetingLogId", "EditedAtUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_PostMeetingLogs_MeetingRequestId",
            schema: "commerce",
            table: "PostMeetingLogs",
            column: "MeetingRequestId",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_PostMeetingLogs_WholesalerBusinessId_RetailerBusinessId_CreatedAtUtc",
            schema: "commerce",
            table: "PostMeetingLogs",
            columns: new[] { "WholesalerBusinessId", "RetailerBusinessId", "CreatedAtUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_SalesOpportunities_SalespersonMemberId_WholesalerBusinessId_RetailerBusinessId",
            schema: "commerce",
            table: "SalesOpportunities",
            columns: new[] { "SalespersonMemberId", "WholesalerBusinessId", "RetailerBusinessId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_SalesOpportunities_WholesalerBusinessId_RetailerBusinessId",
            schema: "commerce",
            table: "SalesOpportunities",
            columns: new[] { "WholesalerBusinessId", "RetailerBusinessId" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "PostMeetingLogEdits",
            schema: "commerce");

        migrationBuilder.DropTable(
            name: "SalesOpportunities",
            schema: "commerce");

        migrationBuilder.DropTable(
            name: "PostMeetingLogs",
            schema: "commerce");

        migrationBuilder.DropCheckConstraint(
            name: "CK_MeetingRequests_ValidStatus",
            schema: "commerce",
            table: "MeetingRequests");

        migrationBuilder.DropColumn(
            name: "AwaitingLogSinceUtc",
            schema: "commerce",
            table: "MeetingRequests");

        migrationBuilder.DropColumn(
            name: "LogReminderSentAtUtc",
            schema: "commerce",
            table: "MeetingRequests");

        migrationBuilder.AddCheckConstraint(
            name: "CK_MeetingRequests_ValidStatus",
            schema: "commerce",
            table: "MeetingRequests",
            sql: "[Status] IN (1, 2, 3, 4, 5, 6)");
    }
}
