using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Commerce.Data.Migrations;

/// <inheritdoc />
public partial class _20261226122631_AddCommerceRolesAndBusiness : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(
            name: "commerce");

        migrationBuilder.CreateTable(
            name: "Businesses",
            schema: "commerce",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OwnerMemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Name = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                ContactEmail = table.Column<string>(type: "nvarchar(254)", maxLength: 254, nullable: false),
                IsNotVatRegistered = table.Column<bool>(type: "bit", nullable: false),
                VatNumber = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                AddressLine1 = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                AddressLine2 = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: true),
                Place = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                Postcode = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: true),
                IsComplete = table.Column<bool>(type: "bit", nullable: false),
                CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Businesses", x => x.Id);
                table.CheckConstraint("CK_Businesses_VatOrNotRegistered", "([IsNotVatRegistered] = 0 OR [VatNumber] IS NULL)");
            });

        migrationBuilder.CreateTable(
            name: "MemberRoles",
            schema: "commerce",
            columns: table => new
            {
                MemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Role = table.Column<int>(type: "int", nullable: false),
                IsDefault = table.Column<bool>(type: "bit", nullable: false),
                AddedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_MemberRoles", x => new { x.MemberId, x.Role });
                table.CheckConstraint("CK_MemberRoles_ValidRole", "[Role] IN (1, 2, 3, 4)");
            });

        migrationBuilder.CreateTable(
            name: "BusinessChanges",
            schema: "commerce",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                BusinessId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ChangedByMemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ChangedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                ChangedFields = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                Name = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                ContactEmail = table.Column<string>(type: "nvarchar(254)", maxLength: 254, nullable: false),
                IsNotVatRegistered = table.Column<bool>(type: "bit", nullable: false),
                VatNumber = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                AddressLine1 = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                AddressLine2 = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: true),
                Place = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                Postcode = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: true),
                IsComplete = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_BusinessChanges", x => x.Id);
                table.ForeignKey(
                    name: "FK_BusinessChanges_Businesses_BusinessId",
                    column: x => x.BusinessId,
                    principalSchema: "commerce",
                    principalTable: "Businesses",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_BusinessChanges_BusinessId_ChangedAtUtc",
            schema: "commerce",
            table: "BusinessChanges",
            columns: new[] { "BusinessId", "ChangedAtUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_BusinessChanges_ChangedByMemberId",
            schema: "commerce",
            table: "BusinessChanges",
            column: "ChangedByMemberId");

        migrationBuilder.CreateIndex(
            name: "IX_Businesses_IsComplete",
            schema: "commerce",
            table: "Businesses",
            column: "IsComplete",
            filter: "[IsComplete] = 1");

        migrationBuilder.CreateIndex(
            name: "IX_Businesses_OwnerMemberId",
            schema: "commerce",
            table: "Businesses",
            column: "OwnerMemberId",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_MemberRoles_OneDefault",
            schema: "commerce",
            table: "MemberRoles",
            column: "MemberId",
            unique: true,
            filter: "[IsDefault] = 1");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "BusinessChanges",
            schema: "commerce");

        migrationBuilder.DropTable(
            name: "MemberRoles",
            schema: "commerce");

        migrationBuilder.DropTable(
            name: "Businesses",
            schema: "commerce");
    }
}
