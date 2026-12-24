using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Api.Modules.Members.Data.Migrations;

/// <inheritdoc />
public partial class AddVerifications : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "EvidenceViews",
            schema: "members",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                VerificationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                PictureId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                AccountId = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false, collation: "Latin1_General_100_BIN2"),
                AtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_EvidenceViews", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "OutgoingAlerts",
            schema: "members",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                AlertId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                MemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Kind = table.Column<int>(type: "int", nullable: true),
                SubjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Title = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                ActorId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_OutgoingAlerts", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Verifications",
            schema: "members",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                MemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Kind = table.Column<int>(type: "int", nullable: false),
                Place = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                SentAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                FullName = table.Column<byte[]>(type: "varbinary(max)", nullable: true),
                Status = table.Column<int>(type: "int", nullable: false),
                DecidedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                DecidedBy = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: true, collation: "Latin1_General_100_BIN2"),
                Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                HasMoved = table.Column<bool>(type: "bit", nullable: false),
                Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Verifications", x => x.Id);
                table.CheckConstraint("CK_Verifications_NameOnlyWhilePending", "[Status] = 0 OR [FullName] IS NULL");
                table.ForeignKey(
                    name: "FK_Verifications_Members_MemberId",
                    column: x => x.MemberId,
                    principalSchema: "members",
                    principalTable: "Members",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "EvidencePictures",
            schema: "members",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                VerificationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Position = table.Column<int>(type: "int", nullable: false),
                Content = table.Column<byte[]>(type: "varbinary(max)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_EvidencePictures", x => x.Id);
                table.ForeignKey(
                    name: "FK_EvidencePictures_Verifications_VerificationId",
                    column: x => x.VerificationId,
                    principalSchema: "members",
                    principalTable: "Verifications",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_EvidencePictures_VerificationId",
            schema: "members",
            table: "EvidencePictures",
            column: "VerificationId");

        migrationBuilder.CreateIndex(
            name: "IX_EvidenceViews_VerificationId",
            schema: "members",
            table: "EvidenceViews",
            column: "VerificationId");

        migrationBuilder.CreateIndex(
            name: "IX_Verifications_MemberId_Status",
            schema: "members",
            table: "Verifications",
            columns: new[] { "MemberId", "Status" });

        migrationBuilder.CreateIndex(
            name: "IX_Verifications_OnePending",
            schema: "members",
            table: "Verifications",
            column: "MemberId",
            unique: true,
            filter: "[Status] = 0");

        migrationBuilder.CreateIndex(
            name: "IX_Verifications_Status_SentAtUtc",
            schema: "members",
            table: "Verifications",
            columns: new[] { "Status", "SentAtUtc" });

        migrationBuilder.Sql(
            """
            EXEC(N'CREATE TRIGGER [members].[TR_EvidenceViews_Permanent] ON [members].[EvidenceViews] INSTEAD OF UPDATE, DELETE AS
                THROW 51000, ''EvidenceViews is a permanent record. Its rows cannot be changed or deleted.'', 1;');
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "EvidencePictures",
            schema: "members");

        migrationBuilder.DropTable(
            name: "EvidenceViews",
            schema: "members");

        migrationBuilder.DropTable(
            name: "OutgoingAlerts",
            schema: "members");

        migrationBuilder.DropTable(
            name: "Verifications",
            schema: "members");
    }
}
