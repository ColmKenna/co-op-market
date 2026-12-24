using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Moderation.Data.Migrations;

/// <inheritdoc />
public partial class AddModeration : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(
            name: "moderation");

        migrationBuilder.CreateTable(
            name: "Cases",
            schema: "moderation",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                SubjectType = table.Column<int>(type: "int", nullable: false),
                SubjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                MemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Title = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                Description = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                OpenedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                ReportCount = table.Column<int>(type: "int", nullable: false),
                Severity = table.Column<int>(type: "int", nullable: false),
                IsRanked = table.Column<bool>(type: "bit", nullable: false),
                Outcome = table.Column<int>(type: "int", nullable: true),
                Note = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                ClosedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                MustRemoveListing = table.Column<bool>(type: "bit", nullable: false),
                Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Cases", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "ConversationAccesses",
            schema: "moderation",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                ConversationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                CaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                AccountId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false, collation: "Latin1_General_100_BIN2"),
                AtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ConversationAccesses", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "OutgoingAlerts",
            schema: "moderation",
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
            name: "CaseEvents",
            schema: "moderation",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                CaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                AccountId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false, collation: "Latin1_General_100_BIN2"),
                AtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                Kind = table.Column<int>(type: "int", nullable: false),
                Detail = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CaseEvents", x => x.Id);
                table.ForeignKey(
                    name: "FK_CaseEvents_Cases_CaseId",
                    column: x => x.CaseId,
                    principalSchema: "moderation",
                    principalTable: "Cases",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "Reports",
            schema: "moderation",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                CaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ReporterId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Reason = table.Column<int>(type: "int", nullable: false),
                Details = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                ReportedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Reports", x => x.Id);
                table.ForeignKey(
                    name: "FK_Reports_Cases_CaseId",
                    column: x => x.CaseId,
                    principalSchema: "moderation",
                    principalTable: "Cases",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_CaseEvents_CaseId",
            schema: "moderation",
            table: "CaseEvents",
            column: "CaseId");

        migrationBuilder.CreateIndex(
            name: "IX_Cases_ClosedAtUtc",
            schema: "moderation",
            table: "Cases",
            column: "ClosedAtUtc");

        migrationBuilder.CreateIndex(
            name: "IX_Cases_MemberId",
            schema: "moderation",
            table: "Cases",
            column: "MemberId");

        migrationBuilder.CreateIndex(
            name: "IX_Cases_MustRemoveListing",
            schema: "moderation",
            table: "Cases",
            column: "MustRemoveListing",
            filter: "[MustRemoveListing] = 1");

        migrationBuilder.CreateIndex(
            name: "IX_Cases_SubjectType_SubjectId_MemberId",
            schema: "moderation",
            table: "Cases",
            columns: new[] { "SubjectType", "SubjectId", "MemberId" },
            unique: true,
            filter: "[Outcome] IS NULL");

        migrationBuilder.CreateIndex(
            name: "IX_ConversationAccesses_ConversationId",
            schema: "moderation",
            table: "ConversationAccesses",
            column: "ConversationId");

        migrationBuilder.CreateIndex(
            name: "IX_Reports_CaseId",
            schema: "moderation",
            table: "Reports",
            column: "CaseId");

        migrationBuilder.Sql(
            """
            EXEC(N'CREATE TRIGGER [moderation].[TR_ConversationAccesses_Permanent] ON [moderation].[ConversationAccesses] INSTEAD OF UPDATE, DELETE AS
                THROW 51000, ''ConversationAccesses is a permanent record. Its rows cannot be changed or deleted.'', 1;');
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "CaseEvents",
            schema: "moderation");

        migrationBuilder.DropTable(
            name: "ConversationAccesses",
            schema: "moderation");

        migrationBuilder.DropTable(
            name: "OutgoingAlerts",
            schema: "moderation");

        migrationBuilder.DropTable(
            name: "Reports",
            schema: "moderation");

        migrationBuilder.DropTable(
            name: "Cases",
            schema: "moderation");
    }
}
