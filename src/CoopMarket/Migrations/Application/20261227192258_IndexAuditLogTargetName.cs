using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Migrations.Application;

/// <inheritdoc />
public partial class _20261227192258_IndexAuditLogTargetName : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            DISABLE TRIGGER [dbo].[TR_AuditLogEntries_Permanent] ON [dbo].[AuditLogEntries];
            BEGIN TRY
                UPDATE [dbo].[AuditLogEntries]
                SET [TargetName] = LEFT([TargetName], 450)
                WHERE [TargetName] IS NOT NULL AND DATALENGTH([TargetName]) > 900;
            END TRY
            BEGIN CATCH
                ENABLE TRIGGER [dbo].[TR_AuditLogEntries_Permanent] ON [dbo].[AuditLogEntries];
                THROW;
            END CATCH;
            ENABLE TRIGGER [dbo].[TR_AuditLogEntries_Permanent] ON [dbo].[AuditLogEntries];
            """);

        migrationBuilder.AlterColumn<string>(
            name: "TargetName",
            table: "AuditLogEntries",
            type: "nvarchar(450)",
            maxLength: 450,
            nullable: true,
            oldClrType: typeof(string),
            oldType: "nvarchar(max)",
            oldNullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_AuditLogEntries_TargetName",
            table: "AuditLogEntries",
            column: "TargetName");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_AuditLogEntries_TargetName",
            table: "AuditLogEntries");

        migrationBuilder.AlterColumn<string>(
            name: "TargetName",
            table: "AuditLogEntries",
            type: "nvarchar(max)",
            nullable: true,
            oldClrType: typeof(string),
            oldType: "nvarchar(450)",
            oldMaxLength: 450,
            oldNullable: true);
    }
}
