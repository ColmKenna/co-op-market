using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Exchanges.Data.Migrations;

/// <inheritdoc />
public partial class AddClaims : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "OpenClaimId",
            schema: "exchanges",
            table: "Exchanges",
            type: "uniqueidentifier",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "Claims",
            schema: "exchanges",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ExchangeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Kind = table.Column<int>(type: "int", nullable: false),
                Status = table.Column<int>(type: "int", nullable: false),
                RaisedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                Wanted = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                WantedId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ClosedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Claims", x => x.Id);
                table.ForeignKey(
                    name: "FK_Claims_Exchanges_ExchangeId",
                    column: x => x.ExchangeId,
                    principalSchema: "exchanges",
                    principalTable: "Exchanges",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "ClaimStatements",
            schema: "exchanges",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ClaimId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                AuthorId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Text = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: false),
                SentAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ClaimStatements", x => x.Id);
                table.ForeignKey(
                    name: "FK_ClaimStatements_Claims_ClaimId",
                    column: x => x.ClaimId,
                    principalSchema: "exchanges",
                    principalTable: "Claims",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "ClaimPhotos",
            schema: "exchanges",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                StatementId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Position = table.Column<int>(type: "int", nullable: false),
                Content = table.Column<byte[]>(type: "varbinary(max)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ClaimPhotos", x => x.Id);
                table.ForeignKey(
                    name: "FK_ClaimPhotos_ClaimStatements_StatementId",
                    column: x => x.StatementId,
                    principalSchema: "exchanges",
                    principalTable: "ClaimStatements",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_ClaimPhotos_StatementId",
            schema: "exchanges",
            table: "ClaimPhotos",
            column: "StatementId");

        migrationBuilder.CreateIndex(
            name: "IX_Claims_ClosedAtUtc",
            schema: "exchanges",
            table: "Claims",
            column: "ClosedAtUtc");

        migrationBuilder.CreateIndex(
            name: "IX_Claims_ExchangeId",
            schema: "exchanges",
            table: "Claims",
            column: "ExchangeId");

        migrationBuilder.CreateIndex(
            name: "IX_Claims_Open",
            schema: "exchanges",
            table: "Claims",
            column: "ExchangeId",
            unique: true,
            filter: "[ClosedAtUtc] IS NULL");

        migrationBuilder.CreateIndex(
            name: "IX_ClaimStatements_AuthorId",
            schema: "exchanges",
            table: "ClaimStatements",
            column: "AuthorId");

        migrationBuilder.CreateIndex(
            name: "IX_ClaimStatements_ClaimId",
            schema: "exchanges",
            table: "ClaimStatements",
            column: "ClaimId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ClaimPhotos",
            schema: "exchanges");

        migrationBuilder.DropTable(
            name: "ClaimStatements",
            schema: "exchanges");

        migrationBuilder.DropTable(
            name: "Claims",
            schema: "exchanges");

        migrationBuilder.DropColumn(
            name: "OpenClaimId",
            schema: "exchanges",
            table: "Exchanges");
    }
}
