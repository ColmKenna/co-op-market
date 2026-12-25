using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Exchanges.Data.Migrations;

/// <inheritdoc />
public partial class AddClaimDecisions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "DecidedBy",
            schema: "exchanges",
            table: "Claims",
            type: "nvarchar(450)",
            maxLength: 450,
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "Decision",
            schema: "exchanges",
            table: "Claims",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Reason",
            schema: "exchanges",
            table: "Claims",
            type: "nvarchar(1000)",
            maxLength: 1000,
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "Steps",
            schema: "exchanges",
            table: "Claims",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.CreateTable(
            name: "ClaimQuestions",
            schema: "exchanges",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ClaimId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                MemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Text = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                AskedBy = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                AskedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                AnsweredAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ClaimQuestions", x => x.Id);
                table.ForeignKey(
                    name: "FK_ClaimQuestions_Claims_ClaimId",
                    column: x => x.ClaimId,
                    principalSchema: "exchanges",
                    principalTable: "Claims",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_ClaimQuestions_ClaimId",
            schema: "exchanges",
            table: "ClaimQuestions",
            column: "ClaimId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ClaimQuestions",
            schema: "exchanges");

        migrationBuilder.DropColumn(
            name: "DecidedBy",
            schema: "exchanges",
            table: "Claims");

        migrationBuilder.DropColumn(
            name: "Decision",
            schema: "exchanges",
            table: "Claims");

        migrationBuilder.DropColumn(
            name: "Reason",
            schema: "exchanges",
            table: "Claims");

        migrationBuilder.DropColumn(
            name: "Steps",
            schema: "exchanges",
            table: "Claims");
    }
}
