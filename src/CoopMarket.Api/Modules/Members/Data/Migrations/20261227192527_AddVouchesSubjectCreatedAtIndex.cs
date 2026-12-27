using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Members.Data.Migrations;

/// <inheritdoc />
public partial class _20261227192527_AddVouchesSubjectCreatedAtIndex : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_Vouches_SubjectId_CreatedAtUtc_AuthorId",
            schema: "members",
            table: "Vouches",
            columns: new[] { "SubjectId", "CreatedAtUtc", "AuthorId" },
            descending: new[] { false, true, false });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Vouches_SubjectId_CreatedAtUtc_AuthorId",
            schema: "members",
            table: "Vouches");
    }
}
