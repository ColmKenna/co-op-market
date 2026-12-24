using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoopMarket.Migrations.Application;

/// <inheritdoc />
public partial class ProtectAuditLog : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            EXEC(N'CREATE TRIGGER [dbo].[TR_AuditLogEntries_Permanent] ON [dbo].[AuditLogEntries] INSTEAD OF UPDATE, DELETE AS
                THROW 51000, ''AuditLogEntries is a permanent record. Its rows cannot be changed or deleted.'', 1;');
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP TRIGGER [dbo].[TR_AuditLogEntries_Permanent];");
    }
}
