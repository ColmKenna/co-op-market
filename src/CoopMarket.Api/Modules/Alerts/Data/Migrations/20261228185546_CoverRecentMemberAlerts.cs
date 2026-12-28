using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Alerts.Data.Migrations;

/// <inheritdoc />
public partial class _20261228185546_CoverRecentMemberAlerts : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_Alerts_Recent",
            schema: "alerts",
            table: "Alerts",
            columns: new[] { "MemberId", "CreatedAtUtc", "Id" },
            descending: new[] { false, true, false })
            .Annotation("SqlServer:Include", new[] { "Kind", "SubjectId", "Title", "ActorId", "IsSeen" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Alerts_Recent",
            schema: "alerts",
            table: "Alerts");
    }
}
