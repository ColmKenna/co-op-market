using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Commerce.Data.Migrations;

/// <inheritdoc />
public partial class _20270101163232_AddOpportunityPipeline : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "ClosedLostReason",
            schema: "commerce",
            table: "SalesOpportunities",
            type: "nvarchar(500)",
            maxLength: 500,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "SalesOpportunityTransitions",
            schema: "commerce",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OpportunityId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                FromStage = table.Column<int>(type: "int", nullable: true),
                ToStage = table.Column<int>(type: "int", nullable: false),
                ChangedByMemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                IsAutomatic = table.Column<bool>(type: "bit", nullable: false),
                ChangedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SalesOpportunityTransitions", x => x.Id);
                table.CheckConstraint("CK_SalesOpportunityTransitions_ValidFromStage", "[FromStage] IS NULL OR [FromStage] IN (1, 2, 3, 4, 5, 6, 7)");
                table.CheckConstraint("CK_SalesOpportunityTransitions_ValidToStage", "[ToStage] IN (1, 2, 3, 4, 5, 6, 7)");
                table.ForeignKey(
                    name: "FK_SalesOpportunityTransitions_SalesOpportunities_OpportunityId",
                    column: x => x.OpportunityId,
                    principalSchema: "commerce",
                    principalTable: "SalesOpportunities",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_SalesOpportunityTransitions_OpportunityId_ChangedAtUtc",
            schema: "commerce",
            table: "SalesOpportunityTransitions",
            columns: new[] { "OpportunityId", "ChangedAtUtc" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "SalesOpportunityTransitions",
            schema: "commerce");

        migrationBuilder.DropColumn(
            name: "ClosedLostReason",
            schema: "commerce",
            table: "SalesOpportunities");
    }
}
