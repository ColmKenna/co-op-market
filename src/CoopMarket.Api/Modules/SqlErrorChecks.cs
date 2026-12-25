using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules;

/// <summary>SQL Server error checks for duplicate-key constraint violations.</summary>
internal static class SqlErrorChecks
{
    public const int DuplicatePrimaryKey = 2627;
    public const int DuplicateIndexKey = 2601;

    public static bool IsDuplicatePrimaryKey(DbUpdateException error) =>
        error.InnerException is SqlException { Number: DuplicatePrimaryKey };

    public static bool IsDuplicateIndexKey(DbUpdateException error) =>
        error.InnerException is SqlException { Number: DuplicateIndexKey };

    public static bool IsDuplicateKey(DbUpdateException error) =>
        error.InnerException is SqlException { Number: DuplicatePrimaryKey or DuplicateIndexKey };
}
