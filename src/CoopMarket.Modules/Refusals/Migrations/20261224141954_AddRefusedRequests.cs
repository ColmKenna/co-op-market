using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Modules.Refusals.Migrations;

/// <inheritdoc />
public partial class AddRefusedRequests : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(
            name: "security");

        migrationBuilder.CreateTable(
            name: "RefusedRequests",
            schema: "security",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                RefusedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                AccountId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false, collation: "Latin1_General_100_BIN2"),
                Site = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                Method = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                Address = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: false),
                TraceId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_RefusedRequests", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_RefusedRequests_AccountId_RefusedAtUtc",
            schema: "security",
            table: "RefusedRequests",
            columns: new[] { "AccountId", "RefusedAtUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_RefusedRequests_RefusedAtUtc",
            schema: "security",
            table: "RefusedRequests",
            column: "RefusedAtUtc");

        migrationBuilder.Sql(
            """
            EXEC(N'CREATE TRIGGER [security].[TR_RefusedRequests_Permanent] ON [security].[RefusedRequests] INSTEAD OF UPDATE, DELETE AS
                THROW 51000, ''RefusedRequests is a permanent record. Its rows cannot be changed or deleted.'', 1;');
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "RefusedRequests",
            schema: "security");
    }
}
