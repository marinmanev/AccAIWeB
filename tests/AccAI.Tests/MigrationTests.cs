using AccAI.Core.Entities;
using AccAI.Data;
using AccAI.Data.Backup;
using AccAI.Data.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AccAI.Tests;

/// <summary>
/// The schema is created only by migrations, so every entity in the model must have one for both databases,
/// and an existing database must upgrade without losing rows.
/// </summary>
public class MigrationTests
{
    /// <summary>The last migration before the tax difference register was added (previous released schema).</summary>
    private const string BeforeTaxDifferences = "20261218170000_VatTurnoverMonitoring";

    private static bool HasPendingModelChanges(AccAIDbContext db)
    {
        var snapshot = db.GetService<IMigrationsAssembly>().ModelSnapshot?.Model
            ?? throw new InvalidOperationException("No model snapshot.");
        if (snapshot is IMutableModel mutable) snapshot = mutable.FinalizeModel();
        snapshot = db.GetService<IModelRuntimeInitializer>().Initialize(snapshot);
        return db.GetService<IMigrationsModelDiffer>().HasDifferences(
            snapshot.GetRelationalModel(), db.GetService<IDesignTimeModel>().Model.GetRelationalModel());
    }

    [Fact]
    public void Sqlite_migrations_cover_the_whole_model()
    {
        using var db = new AccAIDbContext(new DbContextOptionsBuilder<AccAIDbContext>().UseSqlite("Data Source=:memory:").Options);
        Assert.False(HasPendingModelChanges(db), "The SQLite model has changes without a migration. Run: dotnet ef migrations add <Name> -p src/AccAI.Data");
    }

    [Fact]
    public void Postgres_migrations_cover_the_whole_model()
    {
        // Building the model needs no server, so this runs in every test run.
        using var db = new AccAIDbContext(AccAI.Data.Postgres.PostgresDatabase.Options("Host=localhost;Database=unused"));
        Assert.False(HasPendingModelChanges(db), "The PostgreSQL model has changes without a migration. Run: dotnet ef migrations add <Name> -p src/AccAI.Data.Postgres");
    }

    [Fact]
    public void Both_databases_have_the_tax_difference_migration()
    {
        using var sqlite = new AccAIDbContext(new DbContextOptionsBuilder<AccAIDbContext>().UseSqlite("Data Source=:memory:").Options);
        using var pg = new AccAIDbContext(AccAI.Data.Postgres.PostgresDatabase.Options("Host=localhost;Database=unused"));
        foreach (var db in new[] { sqlite, pg })
        {
            var all = db.Database.GetMigrations().ToList();
            Assert.Contains(all, m => m.EndsWith("_TaxDifferenceRegister"));
            Assert.Contains(BeforeTaxDifferences.Split('_')[1], string.Join(",", all));
            var tables = db.GetService<IDesignTimeModel>().Model.GetRelationalModel().Tables.Select(t => t.Name).ToList();
            Assert.Contains("TaxDifferences", tables);
            Assert.Contains("TaxDifferenceReversals", tables);
        }
    }

    /// <summary>
    /// A database at the previous schema (no tax difference tables) with a company and posted data is upgraded;
    /// nothing is lost, the new tables appear, and a reversal cannot point to a missing difference.
    /// Runs on PostgreSQL when ACCAI_TEST_POSTGRES is set, otherwise on SQLite.
    /// </summary>
    [Fact]
    public async Task An_existing_database_upgrades_to_the_tax_difference_register()
    {
        string? pg = null;
        SqliteConnection? conn = null;
        AccAIDbContext Open() => pg != null
            ? new AccAIDbContext(AccAI.Data.Postgres.PostgresDatabase.Options(pg))
            : new AccAIDbContext(new DbContextOptionsBuilder<AccAIDbContext>().UseSqlite(conn!).Options);
        if (TestDb.PostgresServer is string server)
            pg = new Npgsql.NpgsqlConnectionStringBuilder(server) { Database = "accai_test_" + Guid.NewGuid().ToString("N") }.ToString();
        else
        {
            conn = new SqliteConnection("Data Source=:memory:");
            conn.Open();
        }
        try
        {
            int companyId;
            await using (var old = Open())
            {
                await old.GetService<IMigrator>().MigrateAsync(BeforeTaxDifferences);
                Assert.DoesNotContain("TaxDifferences", await TablesAsync(old));
                // Rows are written with SQL against the old tables: the current entity classes have columns the old schema lacks.
                companyId = await InsertAsync(old, "Companies", new() { ["Name"] = "Стара ЕООД", ["Eik"] = "121684727" });
                await InsertAsync(old, "FiscalYears", new() { ["CompanyId"] = companyId, ["Year"] = 2026 });
                await InsertAsync(old, "TaxLossCarryForwards", new() { ["CompanyId"] = companyId, ["OriginYear"] = 2025, ["Amount"] = 500m });
            }

            await using (var db = Open())
            {
                Assert.Contains(await db.Database.GetPendingMigrationsAsync(), m => m.EndsWith("_TaxDifferenceRegister"));
                AccAI.Data.Database.Migrate(db);
                Assert.Empty(await db.Database.GetPendingMigrationsAsync());
                var tables = await TablesAsync(db);
                Assert.Contains("TaxDifferences", tables);
                Assert.Contains("TaxDifferenceReversals", tables);

                // Existing rows are kept.
                Assert.Equal("Стара ЕООД", (await db.Companies.SingleAsync(c => c.Id == companyId)).Name);
                Assert.Equal(500m, (await db.TaxLossCarryForwards.SingleAsync(l => l.CompanyId == companyId)).Amount);
                Assert.True(await db.FiscalYears.AnyAsync(f => f.CompanyId == companyId && f.Year == 2026));

                // The new tables work, and the foreign key keeps reversals tied to an existing difference.
                var (temporary, _) = await TestDb.AddTaxDifferencesAsync(db, companyId);
                db.TaxDifferenceReversals.Add(new TaxDifferenceReversal { CompanyId = companyId, TaxDifferenceId = temporary.Id + 1000, Year = 2026, Amount = 1m });
                await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            }
        }
        finally
        {
            if (pg != null) { await using var drop = Open(); await drop.Database.EnsureDeletedAsync(); }
            conn?.Dispose();
        }
    }

    /// <summary>
    /// Inserts a row with the given values and a neutral value for every other NOT NULL column of the table as it exists
    /// in this database. Returns the new id.
    /// </summary>
    private static async Task<int> InsertAsync(AccAIDbContext db, string table, Dictionary<string, object> values)
    {
        var pg = db.Database.IsNpgsql();
        var columns = pg
            ? await db.Database.SqlQueryRaw<ColumnInfo>(
                "SELECT column_name AS \"Name\", data_type AS \"Type\", (is_nullable = 'NO') AS \"NotNull\", (column_default IS NOT NULL OR is_identity = 'YES') AS \"HasDefault\" " +
                "FROM information_schema.columns WHERE table_schema = 'public' AND table_name = {0}", table).ToListAsync()
            : await db.Database.SqlQueryRaw<ColumnInfo>(
                "SELECT name AS \"Name\", type AS \"Type\", \"notnull\" = 1 AS \"NotNull\", (dflt_value IS NOT NULL OR pk = 1) AS \"HasDefault\" FROM pragma_table_info({0})", table).ToListAsync();
        var row = new Dictionary<string, object>(values);
        foreach (var c in columns.Where(c => c.NotNull && !c.HasDefault && c.Name != "Id" && !row.ContainsKey(c.Name)))
        {
            var type = c.Type.ToLowerInvariant();
            row[c.Name] = type.Contains("bool") ? false
                : type.Contains("date") && !type.Contains("time") ? new DateOnly(2026, 1, 1)
                : type.Contains("timestamp") ? DateTime.UtcNow
                : type.Contains("int") ? 0
                : type.Contains("numeric") ? 0m
                // SQLite keeps decimals in TEXT columns too, so "0" reads back as a number as well as a string.
                : (object)(pg ? "" : "0");
        }
        if (!pg)
        {
            // SQLite stores dates and decimals as text in this model.
            foreach (var k in row.Keys.ToList())
                row[k] = row[k] switch { DateOnly d => d.ToString("yyyy-MM-dd"), decimal m => m.ToString(System.Globalization.CultureInfo.InvariantCulture), var v => v };
            if (table == "FiscalYears") { row["StartDate"] = "2026-01-01"; row["EndDate"] = "2026-12-31"; }
        }
        else if (table == "FiscalYears") { row["StartDate"] = new DateOnly(2026, 1, 1); row["EndDate"] = new DateOnly(2026, 12, 31); }
        var names = row.Keys.ToList();
        var sql = $"INSERT INTO \"{table}\" ({string.Join(", ", names.Select(n => $"\"{n}\""))}) VALUES ({string.Join(", ", names.Select((_, i) => "{" + i + "}"))}) RETURNING \"Id\"";
        return (await db.Database.SqlQueryRaw<int>(sql, names.Select(n => row[n]).ToArray()).ToListAsync()).Single();
    }

    private sealed record ColumnInfo(string Name, string Type, bool NotNull, bool HasDefault);

    private static async Task<List<string>> TablesAsync(AccAIDbContext db)
    {
        var sql = db.Database.IsNpgsql()
            ? "SELECT table_name AS \"Value\" FROM information_schema.tables WHERE table_schema = 'public'"
            : "SELECT name AS \"Value\" FROM sqlite_master WHERE type = 'table'";
        return await db.Database.SqlQueryRaw<string>(sql).ToListAsync();
    }

    [Fact]
    public void Row_copy_sql_is_valid_when_a_table_has_no_columns_besides_the_id()
    {
        // The import used to build "SELECT Id,  FROM ..." for such tables, a syntax error.
        Assert.Equal("SELECT Id FROM \"T\"", DataTransfer.SelectSql("T", []));
        Assert.Equal("INSERT INTO \"T\" DEFAULT VALUES; SELECT last_insert_rowid();", DataTransfer.InsertSql("T", []));
        Assert.Equal("SELECT Id, \"A\", \"B\" FROM \"T\"", DataTransfer.SelectSql("T", ["A", "B"]));

        using var c = new SqliteConnection("Data Source=:memory:");
        c.Open();
        using (var create = c.CreateCommand()) { create.CommandText = "CREATE TABLE \"T\" (Id INTEGER PRIMARY KEY AUTOINCREMENT)"; create.ExecuteNonQuery(); }
        using (var insert = c.CreateCommand()) { insert.CommandText = DataTransfer.InsertSql("T", []); Assert.Equal(1L, insert.ExecuteScalar()); }
        using var select = c.CreateCommand();
        select.CommandText = DataTransfer.SelectSql("T", []);
        Assert.Equal(1L, select.ExecuteScalar());
    }

    [Fact]
    public void Every_table_in_the_transfer_plan_exists_in_the_model()
    {
        using var db = new AccAIDbContext(new DbContextOptionsBuilder<AccAIDbContext>().UseSqlite("Data Source=:memory:").Options);
        var tables = db.Model.GetEntityTypes().Where(t => !t.IsOwned()).Select(t => t.GetTableName()).ToHashSet();
        foreach (var (table, refs) in DataTransfer.Plan)
        {
            Assert.Contains(table, tables);
            foreach (var (_, target) in refs) Assert.Contains(target, tables);
        }
        // And every company table is moved: a table with CompanyId that is not in the plan would be lost on export.
        var planned = DataTransfer.Plan.Select(p => p.Table).ToHashSet();
        var companyTables = db.Model.GetEntityTypes()
            .Where(t => !t.IsOwned() && t.FindProperty("CompanyId") != null && t.GetTableName() is not ("Companies" or "AuditLog"))
            .Select(t => t.GetTableName()!);
        foreach (var t in companyTables) Assert.Contains(t, planned);
        foreach (var (child, _, _) in DataTransfer.Children) Assert.Contains(child, planned);
    }
}
