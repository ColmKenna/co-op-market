using Duende.IdentityServer.EntityFramework.DbContexts;
using CoopMarket.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace CoopMarket.Admin.IntegrationTests.Infrastructure;

[Collection(Task02SqlServerCollection.Name)]
public sealed class DatabaseSchemaReadinessTests
{
    private readonly Task02SqlServerFactory _factory;

    public DatabaseSchemaReadinessTests(Task02SqlServerFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Should_PassReadOnlyReadinessValidation_When_FullyMigratedDatabases()
    {
        await _factory.RunInScopeAsync(services => services
            .GetRequiredService<IDatabaseSchemaReadinessValidator>()
            .EnsureReadyAsync());
    }

    [Fact]
    public async Task Should_ContainAuditFilterIndexes_When_FullyMigratedIdentityDatabase()
    {
        string[] expectedIndexes = new[]
        {
            "IX_AuditLogEntries_ActorSubjectId_Timestamp",
            "IX_AuditLogEntries_TargetId_Timestamp",
            "IX_AuditLogEntries_TargetName",
            "IX_AuditLogEntries_Category_Action_Timestamp",
            "IX_AuditLogEntries_Outcome_Timestamp",
            "IX_AuditLogEntries_Action_Timestamp",
            "IX_AuditLogEntries_CorrelationId"
        };

        await using var connection = new SqlConnection(_factory.IdentityConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(
            "SELECT [name] FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.AuditLogEntries');",
            connection);
        await using SqlDataReader reader = await command.ExecuteReaderAsync();

        var actualIndexes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (await reader.ReadAsync()) actualIndexes.Add(reader.GetString(0));

        foreach (string expectedIndex in expectedIndexes) Assert.Contains(expectedIndex, actualIndexes);
    }

    [Fact]
    public async Task Should_ContainAspNetUsersFullNameIndex_When_FullyMigratedIdentityDatabase()
    {
        await using var connection = new SqlConnection(_factory.IdentityConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(
            "SELECT [name] FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.AspNetUsers') AND [name] = N'FullNameIndex';",
            connection);
        object? result = await command.ExecuteScalarAsync();

        Assert.Equal("FullNameIndex", result as string);
    }

    [Fact]
    public async Task Should_ContainPersistedGrantsFilterIndexes_When_FullyMigratedOperationalDatabase()
    {
        string[] expectedIndexes = new[]
        {
            "IX_PersistedGrants_SubjectId_CreationTime_Id",
            "IX_PersistedGrants_ClientId_CreationTime_Id",
            "IX_PersistedGrants_Type_CreationTime_Id"
        };

        await using var connection = new SqlConnection(_factory.OperationalConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(
            "SELECT [name] FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.PersistedGrants');",
            connection);
        await using SqlDataReader reader = await command.ExecuteReaderAsync();

        var actualIndexes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (await reader.ReadAsync()) actualIndexes.Add(reader.GetString(0));

        foreach (string expectedIndex in expectedIndexes) Assert.Contains(expectedIndex, actualIndexes);
    }

    [Fact]
    public async Task Should_ContainPersistedGrantsCreationTimeCoveringIndex_When_FullyMigratedOperationalDatabase()
    {
        await using var connection = new SqlConnection(_factory.OperationalConnectionString);
        await connection.OpenAsync();

        await using var indexCommand = new SqlCommand(
            """
            SELECT i.type_desc, i.is_unique
            FROM sys.indexes AS i
            WHERE i.object_id = OBJECT_ID(N'dbo.PersistedGrants')
              AND i.name = N'IX_PersistedGrants_CreationTime_Covering';
            """,
            connection);

        await using (SqlDataReader reader = await indexCommand.ExecuteReaderAsync())
        {
            Assert.True(await reader.ReadAsync(),
                "Expected IX_PersistedGrants_CreationTime_Covering to exist on dbo.PersistedGrants.");
            Assert.Equal("NONCLUSTERED", reader.GetString(0));
            Assert.False(reader.GetBoolean(1));
        }

        await using var columnsCommand = new SqlCommand(
            """
            SELECT c.name, ic.key_ordinal, ic.is_descending_key, ic.is_included_column
            FROM sys.indexes AS i
            INNER JOIN sys.index_columns AS ic
                ON i.object_id = ic.object_id AND i.index_id = ic.index_id
            INNER JOIN sys.columns AS c
                ON ic.object_id = c.object_id AND ic.column_id = c.column_id
            WHERE i.object_id = OBJECT_ID(N'dbo.PersistedGrants')
              AND i.name = N'IX_PersistedGrants_CreationTime_Covering'
            ORDER BY ic.is_included_column, ic.key_ordinal, ic.index_column_id;
            """,
            connection);

        var keyColumns = new List<(string Name, bool IsDescending)>();
        var includedColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        await using (SqlDataReader reader = await columnsCommand.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                string columnName = reader.GetString(0);
                int keyOrdinal = reader.GetByte(1);
                bool isDescending = reader.GetBoolean(2);
                bool isIncluded = reader.GetBoolean(3);

                if (isIncluded)
                    includedColumns.Add(columnName);
                else if (keyOrdinal > 0)
                    keyColumns.Add((columnName, isDescending));
            }
        }

        Assert.Equal(2, keyColumns.Count);
        Assert.Equal(("CreationTime", true), keyColumns[0]);
        Assert.Equal(("Id", true), keyColumns[1]);

        string[] expectedIncludedColumns =
        {
            "Key",
            "Type",
            "SubjectId",
            "SessionId",
            "ClientId",
            "Description",
            "Expiration"
        };

        Assert.Equal(expectedIncludedColumns.Length, includedColumns.Count);
        foreach (string expectedColumn in expectedIncludedColumns)
            Assert.Contains(expectedColumn, includedColumns);

        Assert.DoesNotContain("Data", includedColumns);
        Assert.DoesNotContain("ConsumedTime", includedColumns);
        Assert.DoesNotContain(keyColumns, k => string.Equals(k.Name, "Data", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(keyColumns, k => string.Equals(k.Name, "ConsumedTime", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Should_FailBeforeSeedAndNameRequiredBundle_When_LegacySchemaWithoutHistory()
    {
        string databaseName = $"Task06_Pending_{Guid.NewGuid():N}";
        var builder = new SqlConnectionStringBuilder(_factory.IdentityConnectionString)
        {
            InitialCatalog = databaseName
        };
        DbContextOptions<ApplicationDbContext> options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer(builder.ConnectionString, sql =>
                sql.MigrationsAssembly(typeof(Program).Assembly.FullName))
            .Options;

        await using var pendingApplicationDb = new ApplicationDbContext(options);
        try
        {
            // Models the old EnsureCreated deployment: current tables exist, but migration
            // history does not. Test setup may create schema; production startup never does.
            await pendingApplicationDb.Database.EnsureCreatedAsync();

            await _factory.RunInScopeAsync(async services =>
            {
                var validator = new DatabaseSchemaReadinessValidator(
                    pendingApplicationDb,
                    services.GetRequiredService<ConfigurationDbContext>(),
                    services.GetRequiredService<PersistedGrantDbContext>(),
                    NullLogger<DatabaseSchemaReadinessValidator>.Instance);

                InvalidOperationException error =
                    await Assert.ThrowsAsync<InvalidOperationException>(() => validator.EnsureReadyAsync());

                Assert.Contains(nameof(ApplicationDbContext), error.Message, StringComparison.Ordinal);
                Assert.Contains("identity", error.Message, StringComparison.Ordinal);
                Assert.False(await pendingApplicationDb.Users.AnyAsync());
            });
        }
        finally
        {
            await pendingApplicationDb.Database.EnsureDeletedAsync();
        }
    }

    [Theory]
    [InlineData(true, "ConfigurationDbContext", "configuration")]
    [InlineData(false, "PersistedGrantDbContext", "operational")]
    public Task Should_NameTheRequiredBundle_When_PendingStoreMigrations(bool configuration, string contextName, string bundle) =>
        _factory.RunInScopeAsync(async sp =>
        {
            DbContext store = configuration ? sp.GetRequiredService<ConfigurationDbContext>()
                : sp.GetRequiredService<PersistedGrantDbContext>();
            string? original = store.Database.GetConnectionString();
            try
            {
                // SQL Server reports all migrations as pending for a database that does not exist.
                store.Database.SetConnectionString(_factory.BuildConnectionString($"NotCreated_{Guid.NewGuid():N}"));
                var validator = sp.GetRequiredService<IDatabaseSchemaReadinessValidator>();
                var error = await Assert.ThrowsAsync<InvalidOperationException>(() => validator.EnsureReadyAsync());
                Assert.Contains($"{contextName} has pending migrations", error.Message);
                Assert.Contains($"'{bundle}' migration bundle", error.Message);
            }
            finally
            {
                store.Database.SetConnectionString(original);
            }
        });

    [Fact]
    public Task Should_ExposeContextAndPreserveCause_When_ConnectionFailure() => _factory.RunInScopeAsync(async sp =>
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer("Server=127.0.0.1,1;Database=missing;User ID=sa;Password=x;Connect Timeout=1;ConnectRetryCount=0")
            .Options;
        await using var unavailable = new ApplicationDbContext(options);
        var validator = new DatabaseSchemaReadinessValidator(unavailable,
            sp.GetRequiredService<ConfigurationDbContext>(), sp.GetRequiredService<PersistedGrantDbContext>(),
            NullLogger<DatabaseSchemaReadinessValidator>.Instance);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => validator.EnsureReadyAsync());
        Assert.Contains("Unable to verify the migration state for ApplicationDbContext", error.Message);
        Assert.IsType<SqlException>(error.InnerException);
    });

    [Theory]
    [InlineData("a%", "abc")]
    [InlineData("a_", "ab")]
    [InlineData("a[", "ab")]
    public async Task Should_MatchOnlyLiteralWildcards_When_SearchingSqlServerWithEscapedPrefix(string prefix, string unrelated)
    {
        await using var connection = new SqlConnection(_factory.IdentityConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(
            "SELECT CASE WHEN @literal LIKE @pattern AND @other NOT LIKE @pattern THEN 1 ELSE 0 END", connection);
        command.Parameters.AddWithValue("@literal", prefix + "suffix");
        command.Parameters.AddWithValue("@other", unrelated);
        command.Parameters.AddWithValue("@pattern", Services.LikeExtensions.EscapeLikePattern(prefix) + "%");
        Assert.Equal(1, await command.ExecuteScalarAsync());
    }

    [Theory]
    [InlineData("NormalizedUserName", "UserNameIndex")]
    [InlineData("NormalizedEmail", "EmailIndex")]
    [InlineData("NormalizedFullName", "FullNameIndex")]
    public async Task Should_UseExpectedIndex_When_SqlServerWithNormalizedPrefixSearch(string column, string index)
    {
        await using var connection = new SqlConnection(_factory.IdentityConnectionString);
        await connection.OpenAsync();
        await using var enable = new SqlCommand("SET SHOWPLAN_XML ON", connection);
        await enable.ExecuteNonQueryAsync();
        try
        {
            // Column names come exclusively from the fixed theory cases above.
            await using var query = new SqlCommand(
                $"SELECT [Id] FROM [dbo].[AspNetUsers] WHERE [{column}] IS NOT NULL AND [{column}] LIKE N'ADMIN%'", connection);
            var xml = System.Xml.Linq.XDocument.Parse(Assert.IsType<string>(await query.ExecuteScalarAsync()));
            System.Xml.Linq.XNamespace ns = "http://schemas.microsoft.com/sqlserver/2004/07/showplan";
            Assert.Contains(xml.Descendants(ns + "IndexScan"), access =>
                access.Element(ns + "SeekPredicates") != null &&
                access.Element(ns + "Object")?.Attribute("Index")?.Value == $"[{index}]");
        }
        finally
        {
            await using var disable = new SqlCommand("SET SHOWPLAN_XML OFF", connection);
            await disable.ExecuteNonQueryAsync();
        }
    }

    [Fact]
    public async Task Should_ContainAdminListDisplayNameAndUniqueIndexes_When_FullyMigratedConfigurationDatabase()
    {
        (string Table, string Index, bool ExpectUnique)[] expectedIndexes =
        {
            ("dbo.Clients", "IX_Clients_ClientId", true),
            ("dbo.Clients", "IX_Clients_ClientName", false),
            ("dbo.ApiResources", "IX_ApiResources_Name", true),
            ("dbo.ApiResources", "IX_ApiResources_DisplayName", false),
            ("dbo.ApiScopes", "IX_ApiScopes_Name", true),
            ("dbo.ApiScopes", "IX_ApiScopes_DisplayName", false),
            ("dbo.IdentityResources", "IX_IdentityResources_Name", true),
            ("dbo.IdentityResources", "IX_IdentityResources_DisplayName", false)
        };

        await using var connection = new SqlConnection(_factory.ConfigurationConnectionString);
        await connection.OpenAsync();

        foreach ((string table, string index, bool expectUnique) in expectedIndexes)
        {
            await using var command = new SqlCommand(
                """
                SELECT i.type_desc, i.is_unique
                FROM sys.indexes AS i
                WHERE i.object_id = OBJECT_ID(@tableName)
                  AND i.name = @indexName;
                """,
                connection);
            command.Parameters.AddWithValue("@tableName", table);
            command.Parameters.AddWithValue("@indexName", index);

            await using SqlDataReader reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync(), $"Expected index '{index}' to exist on '{table}'.");
            Assert.Equal("NONCLUSTERED", reader.GetString(0));
            Assert.Equal(expectUnique, reader.GetBoolean(1));
        }
    }

    [Theory]
    [InlineData("Clients", "ClientId", "IX_Clients_ClientId")]
    [InlineData("Clients", "ClientName", "IX_Clients_ClientName")]
    [InlineData("ApiResources", "Name", "IX_ApiResources_Name")]
    [InlineData("ApiResources", "DisplayName", "IX_ApiResources_DisplayName")]
    [InlineData("ApiScopes", "Name", "IX_ApiScopes_Name")]
    [InlineData("ApiScopes", "DisplayName", "IX_ApiScopes_DisplayName")]
    [InlineData("IdentityResources", "Name", "IX_IdentityResources_Name")]
    [InlineData("IdentityResources", "DisplayName", "IX_IdentityResources_DisplayName")]
    public async Task Should_UseExpectedIndex_When_SqlServerWithConfigurationPrefixSearch(
        string table,
        string column,
        string index)
    {
        await using var connection = new SqlConnection(_factory.ConfigurationConnectionString);
        await connection.OpenAsync();
        await using var enable = new SqlCommand("SET SHOWPLAN_XML ON", connection);
        await enable.ExecuteNonQueryAsync();
        try
        {
            // Table and column names come exclusively from the fixed theory cases above.
            await using var query = new SqlCommand(
                $"SELECT [Id] FROM [dbo].[{table}] WHERE [{column}] IS NOT NULL AND [{column}] LIKE N'PREFIX%'",
                connection);
            var xml = System.Xml.Linq.XDocument.Parse(Assert.IsType<string>(await query.ExecuteScalarAsync()));
            System.Xml.Linq.XNamespace ns = "http://schemas.microsoft.com/sqlserver/2004/07/showplan";
            Assert.Contains(xml.Descendants(ns + "IndexScan"), access =>
                access.Element(ns + "SeekPredicates") != null &&
                access.Element(ns + "Object")?.Attribute("Index")?.Value == $"[{index}]");
        }
        finally
        {
            await using var disable = new SqlCommand("SET SHOWPLAN_XML OFF", connection);
            await disable.ExecuteNonQueryAsync();
        }
    }

    [Fact]
    public async Task Should_UseRoleNameIndex_When_SqlServerWithNormalizedRolePrefixSearch()
    {
        await using var connection = new SqlConnection(_factory.IdentityConnectionString);
        await connection.OpenAsync();
        await using var enable = new SqlCommand("SET SHOWPLAN_XML ON", connection);
        await enable.ExecuteNonQueryAsync();
        try
        {
            await using var query = new SqlCommand(
                "SELECT [Id] FROM [dbo].[AspNetRoles] WHERE [NormalizedName] IS NOT NULL AND [NormalizedName] LIKE N'SYSADMIN%'",
                connection);
            var xml = System.Xml.Linq.XDocument.Parse(Assert.IsType<string>(await query.ExecuteScalarAsync()));
            System.Xml.Linq.XNamespace ns = "http://schemas.microsoft.com/sqlserver/2004/07/showplan";
            Assert.Contains(xml.Descendants(ns + "IndexScan"), access =>
                access.Element(ns + "SeekPredicates") != null &&
                access.Element(ns + "Object")?.Attribute("Index")?.Value == "[RoleNameIndex]");
        }
        finally
        {
            await using var disable = new SqlCommand("SET SHOWPLAN_XML OFF", connection);
            await disable.ExecuteNonQueryAsync();
        }
    }

    [Fact]
    public async Task Should_UseIndexSeeksWithoutClusteredScan_When_SqlServerRunsSplitAccountDeletionRedactionQueries()
    {
        string databaseName = $"TargetNamePlan_{Guid.NewGuid():N}";
        string connectionString = _factory.BuildConnectionString(databaseName);
        DbContextOptions<ApplicationDbContext> options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer(connectionString, sql =>
                sql.MigrationsAssembly(typeof(Program).Assembly.FullName))
            .Options;

        await using var db = new ApplicationDbContext(options);
        try
        {
            await db.Database.MigrateAsync();

            // Seed enough rows so the cost-based optimizer evaluates index selectivity realistically.
            var seedRows = Enumerable.Range(1, 500).Select(i => new AuditLogEntry
            {
                Timestamp = new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc).AddSeconds(i),
                CorrelationId = $"corr-{i}",
                ActorSubjectId = $"actor-{i}",
                ActorName = $"actor-{i}@example.com",
                Category = "User",
                Action = "Unlock",
                Outcome = Services.AuditLogs.AuditOutcome.Succeeded,
                ReasonCode = "Succeeded",
                IsSuccess = true,
                TargetId = $"user-{i}",
                TargetName = $"user-{i}@example.com",
                Details = $"Unlocked user 'user-{i}@example.com'"
            });
            db.AuditLogEntries.AddRange(seedRows);
            await db.SaveChangesAsync();

            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync();
            await using (var stats = new SqlCommand("UPDATE STATISTICS [dbo].[AuditLogEntries] WITH FULLSCAN;", connection))
                await stats.ExecuteNonQueryAsync();

            await AssertUsesIndexSeekWithoutClusteredScanAsync(
                connection,
                """
                UPDATE [a]
                SET [a].[TargetId] = CASE WHEN [a].[TargetId] = [a].[TargetName] THEN N'Deleted account' ELSE [a].[TargetId] END,
                    [a].[Details] = REPLACE([a].[Details], [a].[TargetName], N'Deleted account'),
                    [a].[TargetName] = N'Deleted account'
                FROM [dbo].[AuditLogEntries] AS [a]
                WHERE [a].[TargetId] = @p0 AND [a].[TargetName] IS NOT NULL AND [a].[TargetName] <> @p0;
                """,
                "IX_AuditLogEntries_TargetId_Timestamp",
                ("@p0", "user-42"));

            await AssertUsesIndexSeekWithoutClusteredScanAsync(
                connection,
                """
                UPDATE [a]
                SET [a].[TargetId] = CASE WHEN [a].[TargetId] = [a].[TargetName] THEN N'Deleted account' ELSE [a].[TargetId] END,
                    [a].[Details] = REPLACE([a].[Details], [a].[TargetName], N'Deleted account'),
                    [a].[TargetName] = N'Deleted account'
                FROM [dbo].[AuditLogEntries] AS [a]
                WHERE [a].[TargetName] = @p0;
                """,
                "IX_AuditLogEntries_TargetName",
                ("@p0", "user-42@example.com"));

            await AssertUsesIndexSeekWithoutClusteredScanAsync(
                connection,
                """
                UPDATE [a]
                SET [a].[TargetId] = CASE WHEN [a].[TargetId] = [a].[TargetName] THEN N'Deleted account' ELSE [a].[TargetId] END,
                    [a].[Details] = REPLACE([a].[Details], [a].[TargetName], N'Deleted account'),
                    [a].[TargetName] = N'Deleted account'
                FROM [dbo].[AuditLogEntries] AS [a]
                WHERE [a].[TargetName] = @p0 OR [a].[TargetName] = @p1;
                """,
                "IX_AuditLogEntries_TargetName",
                ("@p0", "user-42"),
                ("@p1", "user-42@example.com"));
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }

    [Fact]
    public async Task Should_TruncateLongTargetNameAndKeepTriggerEnabled_When_MigratingExistingRows()
    {
        string databaseName = $"TargetNameMigration_{Guid.NewGuid():N}";
        string connectionString = _factory.BuildConnectionString(databaseName);
        DbContextOptions<ApplicationDbContext> options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer(connectionString, sql =>
                sql.MigrationsAssembly(typeof(Program).Assembly.FullName))
            .Options;

        await using var db = new ApplicationDbContext(options);
        try
        {
            var migrator = db.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
            await migrator.MigrateAsync("20261224231854_DeleteAccounts");

            string longTargetName = "/Admin/Clients/Details/" + new string('x', 577);
            Assert.Equal(600, longTargetName.Length);

            await using (var setupConnection = new SqlConnection(connectionString))
            {
                await setupConnection.OpenAsync();
                await using var insert = new SqlCommand(
                    """
                    INSERT INTO [dbo].[AuditLogEntries]
                        ([Timestamp], [CorrelationId], [ActorSubjectId], [ActorName], [Category], [Action], [Outcome], [ReasonCode], [IsSuccess], [TargetId], [TargetName], [Details])
                    VALUES
                        (SYSUTCDATETIME(), N'long-row', N'actor-1', N'', N'Access', N'OpenPage', N'Denied', N'MissingPermission', 0, NULL, @longTargetName, N'Refused GET request'),
                        (SYSUTCDATETIME(), N'short-row', N'actor-1', N'alice', N'User', N'Unlock', N'Succeeded', N'Succeeded', 1, N'7', N'carol', N'Unlocked user ''carol''');
                    """,
                    setupConnection);
                insert.Parameters.Add("@longTargetName", System.Data.SqlDbType.NVarChar, -1).Value = longTargetName;
                await insert.ExecuteNonQueryAsync();
            }

            await migrator.MigrateAsync();

            AuditLogEntry migratedLong = await db.AuditLogEntries.AsNoTracking().SingleAsync(e => e.CorrelationId == "long-row");
            Assert.Equal(longTargetName[..AuditLogEntry.MaxTargetNameLength], migratedLong.TargetName);

            AuditLogEntry migratedShort = await db.AuditLogEntries.AsNoTracking().SingleAsync(e => e.CorrelationId == "short-row");
            Assert.Equal("carol", migratedShort.TargetName);

            await using var verifyConnection = new SqlConnection(connectionString);
            await verifyConnection.OpenAsync();
            await using (var triggerCheck = new SqlCommand(
                "SELECT is_disabled FROM sys.triggers WHERE name = N'TR_AuditLogEntries_Permanent' AND parent_id = OBJECT_ID(N'dbo.AuditLogEntries');",
                verifyConnection))
            {
                Assert.Equal(false, await triggerCheck.ExecuteScalarAsync());
            }

            SqlException deleteError = await Assert.ThrowsAsync<SqlException>(() =>
                db.Database.ExecuteSqlRawAsync("DELETE FROM [dbo].[AuditLogEntries] WHERE [CorrelationId] = 'short-row'"));
            Assert.Equal(51000, deleteError.Number);

            SqlException updateError = await Assert.ThrowsAsync<SqlException>(() =>
                db.Database.ExecuteSqlRawAsync("UPDATE [dbo].[AuditLogEntries] SET [TargetName] = N'tampered' WHERE [CorrelationId] = 'short-row'"));
            Assert.Equal(51000, updateError.Number);
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }

    private static async Task AssertUsesIndexSeekWithoutClusteredScanAsync(
        SqlConnection connection,
        string sql,
        string expectedIndex,
        params (string Name, string Value)[] parameters)
    {
        await using var enable = new SqlCommand("SET SHOWPLAN_XML ON", connection);
        await enable.ExecuteNonQueryAsync();
        try
        {
            string declarations = string.Join(
                Environment.NewLine,
                parameters.Select(p => $"DECLARE {p.Name} nvarchar({AuditLogEntry.MaxTargetNameLength}) = N'{p.Value.Replace("'", "''", StringComparison.Ordinal)}';"));
            await using var query = new SqlCommand($"{declarations}{Environment.NewLine}{sql}", connection);

            var plans = new List<System.Xml.Linq.XDocument>();
            await using (SqlDataReader reader = await query.ExecuteReaderAsync())
            {
                do
                {
                    while (await reader.ReadAsync())
                        plans.Add(System.Xml.Linq.XDocument.Parse(reader.GetString(0)));
                }
                while (await reader.NextResultAsync());
            }

            Assert.NotEmpty(plans);
            System.Xml.Linq.XNamespace ns = "http://schemas.microsoft.com/sqlserver/2004/07/showplan";

            Assert.Contains(plans.SelectMany(p => p.Descendants(ns + "IndexScan")), access =>
                access.Element(ns + "SeekPredicates") != null &&
                access.Element(ns + "Object")?.Attribute("Index")?.Value == $"[{expectedIndex}]");

            Assert.DoesNotContain(plans.SelectMany(p => p.Descendants(ns + "RelOp")), op =>
                op.Attribute("PhysicalOp")?.Value == "Clustered Index Scan" &&
                op.Descendants(ns + "Object").Any(obj => obj.Attribute("Table")?.Value == "[AuditLogEntries]"));
        }
        finally
        {
            await using var disable = new SqlCommand("SET SHOWPLAN_XML OFF", connection);
            await disable.ExecuteNonQueryAsync();
        }
    }
}
