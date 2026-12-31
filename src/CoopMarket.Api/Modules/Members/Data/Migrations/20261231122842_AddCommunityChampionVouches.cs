using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Members.Data.Migrations;

/// <inheritdoc />
public partial class _20261231122842_AddCommunityChampionVouches : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "IsChampion",
            schema: "members",
            table: "Vouches",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "WithdrawnAtUtc",
            schema: "members",
            table: "Vouches",
            type: "datetimeoffset",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "IsCommunityChampion",
            schema: "members",
            table: "Members",
            type: "bit",
            nullable: false,
            defaultValue: false);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "IsChampion",
            schema: "members",
            table: "Vouches");

        migrationBuilder.DropColumn(
            name: "WithdrawnAtUtc",
            schema: "members",
            table: "Vouches");

        migrationBuilder.DropColumn(
            name: "IsCommunityChampion",
            schema: "members",
            table: "Members");
    }
}
