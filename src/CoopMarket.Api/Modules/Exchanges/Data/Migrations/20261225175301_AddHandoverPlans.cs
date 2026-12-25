using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Exchanges.Data.Migrations;

/// <inheritdoc />
public partial class AddHandoverPlans : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "HandoverPlan_AuthorId",
            schema: "exchanges",
            table: "Exchanges",
            type: "uniqueidentifier",
            nullable: true);

        migrationBuilder.AddColumn<DateOnly>(
            name: "HandoverPlan_Day",
            schema: "exchanges",
            table: "Exchanges",
            type: "date",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "HandoverPlan_Id",
            schema: "exchanges",
            table: "Exchanges",
            type: "uniqueidentifier",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "HandoverPlan_IsAgreed",
            schema: "exchanges",
            table: "Exchanges",
            type: "bit",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "HandoverPlan_Method",
            schema: "exchanges",
            table: "Exchanges",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "HandoverPlan_Place",
            schema: "exchanges",
            table: "Exchanges",
            type: "nvarchar(200)",
            maxLength: 200,
            nullable: true);

        migrationBuilder.AddColumn<TimeOnly>(
            name: "HandoverPlan_Time",
            schema: "exchanges",
            table: "Exchanges",
            type: "time",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "HandoverPlan_AuthorId",
            schema: "exchanges",
            table: "Exchanges");

        migrationBuilder.DropColumn(
            name: "HandoverPlan_Day",
            schema: "exchanges",
            table: "Exchanges");

        migrationBuilder.DropColumn(
            name: "HandoverPlan_Id",
            schema: "exchanges",
            table: "Exchanges");

        migrationBuilder.DropColumn(
            name: "HandoverPlan_IsAgreed",
            schema: "exchanges",
            table: "Exchanges");

        migrationBuilder.DropColumn(
            name: "HandoverPlan_Method",
            schema: "exchanges",
            table: "Exchanges");

        migrationBuilder.DropColumn(
            name: "HandoverPlan_Place",
            schema: "exchanges",
            table: "Exchanges");

        migrationBuilder.DropColumn(
            name: "HandoverPlan_Time",
            schema: "exchanges",
            table: "Exchanges");
    }
}
