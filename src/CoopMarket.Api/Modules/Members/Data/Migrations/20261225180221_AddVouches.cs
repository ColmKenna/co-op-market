using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Members.Data.Migrations;

/// <inheritdoc />
public partial class AddVouches : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Vouches",
            schema: "members",
            columns: table => new
            {
                AuthorId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                SubjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Vouches", x => new { x.SubjectId, x.AuthorId });
                table.CheckConstraint("CK_Vouches_NotOneself", "[AuthorId] <> [SubjectId]");
                table.ForeignKey(
                    name: "FK_Vouches_Members_AuthorId",
                    column: x => x.AuthorId,
                    principalSchema: "members",
                    principalTable: "Members",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_Vouches_Members_SubjectId",
                    column: x => x.SubjectId,
                    principalSchema: "members",
                    principalTable: "Members",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Vouches_AuthorId",
            schema: "members",
            table: "Vouches",
            column: "AuthorId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "Vouches",
            schema: "members");
    }
}
