using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Members.Data.Migrations;

/// <inheritdoc />
public partial class AddMemberArea : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<double>(
            name: "Area_Latitude",
            schema: "members",
            table: "Members",
            type: "float",
            nullable: true);

        migrationBuilder.AddColumn<double>(
            name: "Area_Longitude",
            schema: "members",
            table: "Members",
            type: "float",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Area_Name",
            schema: "members",
            table: "Members",
            type: "nvarchar(100)",
            maxLength: 100,
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "Area_Latitude",
            schema: "members",
            table: "Members");

        migrationBuilder.DropColumn(
            name: "Area_Longitude",
            schema: "members",
            table: "Members");

        migrationBuilder.DropColumn(
            name: "Area_Name",
            schema: "members",
            table: "Members");
    }
}
