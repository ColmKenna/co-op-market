using System.Xml.Linq;
using Microsoft.Data.SqlClient;

namespace CoopMarket.Platform.IntegrationTests;

/// <summary>Replays a captured SELECT with its original parameters on the isolated test database.</summary>
internal sealed class SqlReadPlan(XDocument document)
{
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/sqlserver/2004/07/showplan";
    private IEnumerable<XElement> Operators => document.Descendants(Ns + "RelOp");
    public bool Sorts => Operators.Any(op => (string?)op.Attribute("PhysicalOp") == "Sort");

    public bool Seeks(string index) => Operators.Any(op =>
        (string?)op.Attribute("PhysicalOp") is "Index Seek" or "Clustered Index Seek" &&
        (string?)op.Element(Ns + "IndexScan")?.Element(Ns + "Object")?.Attribute("Index") == $"[{index}]");

    internal string Breakdown() => string.Join(", ", Operators.Select(op =>
        $"{(string?)op.Element(Ns + "IndexScan")?.Element(Ns + "Object")?.Attribute("Table")} " +
        $"{(string?)op.Attribute("PhysicalOp")}: " +
        (op.Element(Ns + "RunTimeInformation")?.Elements(Ns + "RunTimeCountersPerThread")
            .Sum(t => (long?)t.Attribute("ActualLogicalReads") ?? 0) ?? 0)));

    public long LogicalReads => document.Descendants(Ns + "RunTimeCountersPerThread")
        .Sum(counter => (long?)counter.Attribute("ActualLogicalReads") ?? 0);

    public static async Task<SqlReadPlan> CaptureAsync(string connectionString, CapturedSqlCommand query)
    {
        Assert.StartsWith("SELECT", query.CommandText.TrimStart(), StringComparison.OrdinalIgnoreCase);
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using (var enable = new SqlCommand("SET STATISTICS XML ON;", connection))
            await enable.ExecuteNonQueryAsync();

        await using var command = new SqlCommand(query.CommandText, connection);
        foreach (var (name, value, type, size) in query.Parameters)
            command.Parameters.Add(name, type, size).Value = value ?? DBNull.Value;
        await using var reader = await command.ExecuteReaderAsync();
        do
        {
            if (reader.FieldCount == 1 && reader.GetName(0).Contains("Showplan", StringComparison.OrdinalIgnoreCase)
                && await reader.ReadAsync())
                return new SqlReadPlan(XDocument.Parse(reader.GetString(0)));
        }
        while (await reader.NextResultAsync());
        throw new InvalidOperationException("SQL Server returned no query plan.");
    }
}
