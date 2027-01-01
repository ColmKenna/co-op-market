using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Commerce.Data.Migrations;

/// <inheritdoc />
public partial class _20270101144122_AddMeetingPrivatePrepNotes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "PrivatePrepNotes",
            schema: "commerce",
            table: "MeetingRequests",
            type: "nvarchar(1000)",
            maxLength: 1000,
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "PrivatePrepNotes",
            schema: "commerce",
            table: "MeetingRequests");
    }
}
