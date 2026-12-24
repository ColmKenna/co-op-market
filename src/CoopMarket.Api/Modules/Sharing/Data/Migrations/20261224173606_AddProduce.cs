using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Sharing.Data.Migrations;

/// <inheritdoc />
public partial class AddProduce : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "Kind",
            schema: "sharing",
            table: "Listings",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<string>(
            name: "Quantity",
            schema: "sharing",
            table: "Listings",
            type: "nvarchar(50)",
            maxLength: 50,
            nullable: true);

        migrationBuilder.AddColumn<DateOnly>(
            name: "UseBy",
            schema: "sharing",
            table: "Listings",
            type: "date",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "Kind",
            schema: "sharing",
            table: "Listings");

        migrationBuilder.DropColumn(
            name: "Quantity",
            schema: "sharing",
            table: "Listings");

        migrationBuilder.DropColumn(
            name: "UseBy",
            schema: "sharing",
            table: "Listings");
    }
}
