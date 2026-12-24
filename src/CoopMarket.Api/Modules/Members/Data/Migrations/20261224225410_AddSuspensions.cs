using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Members.Data.Migrations;

/// <inheritdoc />
public partial class AddSuspensions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Suspensions",
            schema: "members",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                MemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Reason = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                PrivateNote = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                CaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                StartedBy = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false, collation: "Latin1_General_100_BIN2"),
                StartedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                EndedBy = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: true, collation: "Latin1_General_100_BIN2"),
                EndedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                MustApply = table.Column<bool>(type: "bit", nullable: false),
                Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Suspensions", x => x.Id);
                table.ForeignKey(
                    name: "FK_Suspensions_Members_MemberId",
                    column: x => x.MemberId,
                    principalSchema: "members",
                    principalTable: "Members",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Suspensions_EndedAtUtc",
            schema: "members",
            table: "Suspensions",
            column: "EndedAtUtc");

        migrationBuilder.CreateIndex(
            name: "IX_Suspensions_MemberId_StartedAtUtc",
            schema: "members",
            table: "Suspensions",
            columns: new[] { "MemberId", "StartedAtUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_Suspensions_MustApply",
            schema: "members",
            table: "Suspensions",
            column: "MustApply",
            filter: "[MustApply] = 1");

        migrationBuilder.CreateIndex(
            name: "IX_Suspensions_OneRunning",
            schema: "members",
            table: "Suspensions",
            column: "MemberId",
            unique: true,
            filter: "[EndedAtUtc] IS NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "Suspensions",
            schema: "members");
    }
}
