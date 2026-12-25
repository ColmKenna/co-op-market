using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Alerts.Data.Migrations;

/// <inheritdoc />
public partial class _20261225005128_AddAlertQueryIndexes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Alerts_MemberId_CreatedAtUtc",
            schema: "alerts",
            table: "Alerts");

        migrationBuilder.CreateIndex(
            name: "IX_Alerts_MemberId_IsUrgent_CreatedAtUtc_Id",
            schema: "alerts",
            table: "Alerts",
            columns: new[] { "MemberId", "IsUrgent", "CreatedAtUtc", "Id" },
            descending: new[] { false, false, true, false });

        migrationBuilder.CreateIndex(
            name: "IX_Alerts_Urgent",
            schema: "alerts",
            table: "Alerts",
            columns: new[] { "MemberId", "CreatedAtUtc", "Id" },
            descending: new[] { false, true, false },
            filter: "[IsUrgent] = 1")
            .Annotation("SqlServer:Include", new[] { "SubjectId" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Alerts_MemberId_IsUrgent_CreatedAtUtc_Id",
            schema: "alerts",
            table: "Alerts");

        migrationBuilder.DropIndex(
            name: "IX_Alerts_Urgent",
            schema: "alerts",
            table: "Alerts");

        migrationBuilder.CreateIndex(
            name: "IX_Alerts_MemberId_CreatedAtUtc",
            schema: "alerts",
            table: "Alerts",
            columns: new[] { "MemberId", "CreatedAtUtc" });
    }
}
