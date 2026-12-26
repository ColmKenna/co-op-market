using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Commerce.Data.Migrations;

/// <inheritdoc />
public partial class _20261226175010_AddAffiliations : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Businesses_IsComplete",
            schema: "commerce",
            table: "Businesses");

        migrationBuilder.AddColumn<bool>(
            name: "IsHidden",
            schema: "commerce",
            table: "Businesses",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateTable(
            name: "Affiliations",
            schema: "commerce",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                BusinessId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                WholesalerMemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                SalespersonMemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Status = table.Column<int>(type: "int", nullable: false),
                Note = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                RequestedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                DecidedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                EndedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                EndedByMemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Affiliations", x => x.Id);
                table.CheckConstraint("CK_Affiliations_NotSelf", "[WholesalerMemberId] <> [SalespersonMemberId]");
                table.CheckConstraint("CK_Affiliations_ValidStatus", "[Status] IN (1, 2, 3, 4)");
                table.ForeignKey(
                    name: "FK_Affiliations_Businesses_BusinessId",
                    column: x => x.BusinessId,
                    principalSchema: "commerce",
                    principalTable: "Businesses",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "OutgoingAlerts",
            schema: "commerce",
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

        migrationBuilder.CreateIndex(
            name: "IX_Businesses_IsComplete_IsHidden",
            schema: "commerce",
            table: "Businesses",
            columns: new[] { "IsComplete", "IsHidden" },
            filter: "[IsComplete] = 1 AND [IsHidden] = 0");

        migrationBuilder.CreateIndex(
            name: "IX_Affiliations_OnePendingOrActive",
            schema: "commerce",
            table: "Affiliations",
            columns: new[] { "BusinessId", "SalespersonMemberId" },
            unique: true,
            filter: "[Status] IN (1, 2)");

        migrationBuilder.CreateIndex(
            name: "IX_Affiliations_SalespersonMemberId_Status_RequestedAtUtc",
            schema: "commerce",
            table: "Affiliations",
            columns: new[] { "SalespersonMemberId", "Status", "RequestedAtUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_Affiliations_WholesalerMemberId_Status_RequestedAtUtc",
            schema: "commerce",
            table: "Affiliations",
            columns: new[] { "WholesalerMemberId", "Status", "RequestedAtUtc" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "Affiliations",
            schema: "commerce");

        migrationBuilder.DropTable(
            name: "OutgoingAlerts",
            schema: "commerce");

        migrationBuilder.DropIndex(
            name: "IX_Businesses_IsComplete_IsHidden",
            schema: "commerce",
            table: "Businesses");

        migrationBuilder.DropColumn(
            name: "IsHidden",
            schema: "commerce",
            table: "Businesses");

        migrationBuilder.CreateIndex(
            name: "IX_Businesses_IsComplete",
            schema: "commerce",
            table: "Businesses",
            column: "IsComplete",
            filter: "[IsComplete] = 1");
    }
}
