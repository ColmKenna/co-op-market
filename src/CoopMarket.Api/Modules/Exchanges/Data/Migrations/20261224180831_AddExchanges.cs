using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Exchanges.Data.Migrations;

/// <inheritdoc />
public partial class AddExchanges : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Exchanges",
            schema: "exchanges",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Status = table.Column<int>(type: "int", nullable: false),
                ProposalId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                AgreedId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                AgreedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                ClosedById = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                ClosedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                CloseReason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                MustReleaseListing = table.Column<bool>(type: "bit", nullable: false),
                Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Exchanges", x => x.Id);
                table.ForeignKey(
                    name: "FK_Exchanges_Requests_Id",
                    column: x => x.Id,
                    principalSchema: "exchanges",
                    principalTable: "Requests",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        // Requests that were accepted before exchanges existed.
        migrationBuilder.Sql(
            "INSERT INTO [exchanges].[Exchanges] ([Id], [Status], [MustReleaseListing]) " +
            "SELECT [Id], 0, 0 FROM [exchanges].[Requests] WHERE [Status] = 1;");

        migrationBuilder.CreateTable(
            name: "Messages",
            schema: "exchanges",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ExchangeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                AuthorId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                SentAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                Text = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: false),
                InReturn = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                ReturnBy = table.Column<DateOnly>(type: "date", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Messages", x => x.Id);
                table.ForeignKey(
                    name: "FK_Messages_Exchanges_ExchangeId",
                    column: x => x.ExchangeId,
                    principalSchema: "exchanges",
                    principalTable: "Exchanges",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Exchanges_MustReleaseListing",
            schema: "exchanges",
            table: "Exchanges",
            column: "MustReleaseListing",
            filter: "[MustReleaseListing] = 1");

        migrationBuilder.CreateIndex(
            name: "IX_Messages_ExchangeId_SentAtUtc",
            schema: "exchanges",
            table: "Messages",
            columns: new[] { "ExchangeId", "SentAtUtc" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "Messages",
            schema: "exchanges");

        migrationBuilder.DropTable(
            name: "Exchanges",
            schema: "exchanges");
    }
}
