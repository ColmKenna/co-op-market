using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Sharing.Data.Migrations;

/// <inheritdoc />
public partial class _20261230223640_AddCommunityProjects : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Projects",
            schema: "sharing",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OrganiserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Title = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                Description = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: false),
                ProjectDate = table.Column<DateOnly>(type: "date", nullable: false),
                VolunteersNeeded = table.Column<int>(type: "int", nullable: false),
                CommittedCount = table.Column<int>(type: "int", nullable: false),
                Status = table.Column<int>(type: "int", nullable: false),
                IsHidden = table.Column<bool>(type: "bit", nullable: false),
                PublishedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                ClosedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                Area_Latitude = table.Column<double>(type: "float", nullable: false),
                Area_Longitude = table.Column<double>(type: "float", nullable: false),
                Area_Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Projects", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "ProjectReviews",
            schema: "sharing",
            columns: table => new
            {
                ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                AuthorId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                SubjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Rating = table.Column<int>(type: "int", nullable: false),
                Comment = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                EditedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ProjectReviews", x => new { x.ProjectId, x.AuthorId, x.SubjectId });
                table.ForeignKey(
                    name: "FK_ProjectReviews_Projects_ProjectId",
                    column: x => x.ProjectId,
                    principalSchema: "sharing",
                    principalTable: "Projects",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "VolunteerCommitments",
            schema: "sharing",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                MemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Status = table.Column<int>(type: "int", nullable: false),
                Note = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_VolunteerCommitments", x => x.Id);
                table.ForeignKey(
                    name: "FK_VolunteerCommitments_Projects_ProjectId",
                    column: x => x.ProjectId,
                    principalSchema: "sharing",
                    principalTable: "Projects",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_ProjectReviews_AuthorId_CreatedAtUtc",
            schema: "sharing",
            table: "ProjectReviews",
            columns: new[] { "AuthorId", "CreatedAtUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_ProjectReviews_SubjectId_CreatedAtUtc",
            schema: "sharing",
            table: "ProjectReviews",
            columns: new[] { "SubjectId", "CreatedAtUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_Projects_Nearby",
            schema: "sharing",
            table: "Projects",
            columns: new[] { "IsHidden", "Status", "ProjectDate", "Area_Latitude", "Area_Longitude" })
            .Annotation("SqlServer:Include", new[] { "OrganiserId", "Title", "Area_Name", "VolunteersNeeded", "CommittedCount", "PublishedAtUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_Projects_OrganiserId_PublishedAtUtc",
            schema: "sharing",
            table: "Projects",
            columns: new[] { "OrganiserId", "PublishedAtUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_VolunteerCommitments_MemberId_Status_CreatedAtUtc",
            schema: "sharing",
            table: "VolunteerCommitments",
            columns: new[] { "MemberId", "Status", "CreatedAtUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_VolunteerCommitments_ProjectId_MemberId",
            schema: "sharing",
            table: "VolunteerCommitments",
            columns: new[] { "ProjectId", "MemberId" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ProjectReviews",
            schema: "sharing");

        migrationBuilder.DropTable(
            name: "VolunteerCommitments",
            schema: "sharing");

        migrationBuilder.DropTable(
            name: "Projects",
            schema: "sharing");
    }
}
