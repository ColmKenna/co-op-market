using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Migrations.Application;

/// <inheritdoc />
public partial class DeleteAccounts : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "DeletionNotices",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Email = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                DueAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DeletionNotices", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_DeletionNotices_DueAtUtc",
            table: "DeletionNotices",
            column: "DueAtUtc");

        // What happened stays permanent. Only the name of someone who deleted their account can be replaced.
        migrationBuilder.Sql(
            """
            EXEC(N'ALTER TRIGGER [dbo].[TR_AuditLogEntries_Permanent] ON [dbo].[AuditLogEntries] INSTEAD OF UPDATE, DELETE AS
            BEGIN
                SET NOCOUNT ON;
                DECLARE @gone nvarchar(20) = N''Deleted account'';

                IF (EXISTS (SELECT 1 FROM deleted) AND NOT EXISTS (SELECT 1 FROM inserted))
                    OR EXISTS (
                        SELECT [Id], [Timestamp], [CorrelationId], [ActorSubjectId], [Category], [Action], [Outcome], [ReasonCode], [IsSuccess], [OldValuesJson], [NewValuesJson] FROM inserted
                        EXCEPT
                        SELECT [Id], [Timestamp], [CorrelationId], [ActorSubjectId], [Category], [Action], [Outcome], [ReasonCode], [IsSuccess], [OldValuesJson], [NewValuesJson] FROM deleted)
                    OR EXISTS (
                        SELECT 1 FROM inserted AS i JOIN deleted AS d ON d.[Id] = i.[Id]
                        WHERE (i.[ActorName] <> d.[ActorName] AND i.[ActorName] <> @gone)
                            OR (ISNULL(i.[IpAddress], N'''') <> ISNULL(d.[IpAddress], N'''') AND i.[IpAddress] IS NOT NULL)
                            OR (ISNULL(i.[TargetName], N'''') <> ISNULL(d.[TargetName], N'''') AND ISNULL(i.[TargetName], N'''') <> @gone)
                            OR (ISNULL(i.[TargetId], N'''') <> ISNULL(d.[TargetId], N'''')
                                AND (ISNULL(i.[TargetId], N'''') <> @gone OR ISNULL(d.[TargetName], N'''') <> ISNULL(d.[TargetId], N'''')))
                            OR (ISNULL(i.[Details], N'''') <> ISNULL(d.[Details], N'''')
                                AND ISNULL(i.[Details], N'''') <> ISNULL(REPLACE(d.[Details], d.[TargetName], @gone), N'''')))
                    THROW 51000, ''AuditLogEntries is a permanent record. Its rows cannot be changed or deleted.'', 1;

                UPDATE entry
                SET [ActorName] = i.[ActorName], [IpAddress] = i.[IpAddress], [TargetId] = i.[TargetId],
                    [TargetName] = i.[TargetName], [Details] = i.[Details]
                FROM [dbo].[AuditLogEntries] AS entry JOIN inserted AS i ON i.[Id] = entry.[Id];
            END');
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            EXEC(N'ALTER TRIGGER [dbo].[TR_AuditLogEntries_Permanent] ON [dbo].[AuditLogEntries] INSTEAD OF UPDATE, DELETE AS
                THROW 51000, ''AuditLogEntries is a permanent record. Its rows cannot be changed or deleted.'', 1;');
            """);

        migrationBuilder.DropTable(
            name: "DeletionNotices");
    }
}
