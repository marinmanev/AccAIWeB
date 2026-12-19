using AccAI.Core.Closing;
using AccAI.Data.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Data.Backup;

/// <summary>
/// Full backups (every company and user) and single-company files. Both are plain SQLite files with the
/// program's schema, so an older backup is upgraded to the current schema before it is read.
/// </summary>
public static class DataTransfer
{
    /// <summary>Tables that hang off a parent row instead of carrying a CompanyId.</summary>
    internal static readonly (string Table, string Column, string Parent)[] Children =
    {
        ("JournalLines", "JournalEntryId", "JournalEntries"),
        ("DocumentLines", "DocumentId", "Documents"),
        ("PaymentAllocations", "PaymentId", "Payments"),
        ("Absences", "EmployeeId", "Employees"),
        ("Payslips", "PayrollRunId", "PayrollRuns"),
    };

    /// <summary>
    /// Copy order for importing one company, with the columns that point to other rows.
    /// A reference to a table that comes later (or to the same table) is filled in by a second pass.
    /// </summary>
    internal static readonly (string Table, (string Column, string Target)[] Refs)[] Plan =
    {
        ("Companies", []),
        ("FiscalYears", [("CompanyId", "Companies")]),
        ("Accounts", [("CompanyId", "Companies"), ("ParentId", "Accounts")]),
        ("Contacts", [("CompanyId", "Companies")]),
        ("Items", [("CompanyId", "Companies")]),
        ("Warehouses", [("CompanyId", "Companies")]),
        ("Employees", [("CompanyId", "Companies")]),
        ("Absences", [("EmployeeId", "Employees")]),
        ("Documents", [("CompanyId", "Companies"), ("ContactId", "Contacts"), ("RelatedDocumentId", "Documents"),
            ("JournalEntryId", "JournalEntries"), ("WarehouseId", "Warehouses")]),
        ("VatTurnoverAdjustments", [("CompanyId", "Companies")]),
        ("DocumentLines", [("DocumentId", "Documents"), ("ItemId", "Items"), ("AccountId", "Accounts")]),
        ("JournalEntries", [("CompanyId", "Companies"), ("FiscalYearId", "FiscalYears"), ("DocumentId", "Documents"),
            ("ReversesEntryId", "JournalEntries")]),
        ("JournalLines", [("JournalEntryId", "JournalEntries"), ("AccountId", "Accounts"), ("ContactId", "Contacts")]),
        ("Payments", [("CompanyId", "Companies"), ("MoneyAccountId", "Accounts"), ("CounterAccountId", "Accounts"),
            ("ContactId", "Contacts"), ("JournalEntryId", "JournalEntries")]),
        ("PaymentAllocations", [("PaymentId", "Payments"), ("DocumentId", "Documents")]),
        ("StockMovements", [("CompanyId", "Companies"), ("ItemId", "Items"), ("WarehouseId", "Warehouses"),
            ("DocumentId", "Documents"), ("JournalEntryId", "JournalEntries")]),
        ("FixedAssets", [("CompanyId", "Companies"), ("AssetAccountId", "Accounts"), ("AccumulatedAccountId", "Accounts"),
            ("ExpenseAccountId", "Accounts"), ("DisposalEntryId", "JournalEntries")]),
        ("DepreciationRuns", [("CompanyId", "Companies"), ("JournalEntryId", "JournalEntries")]),
        ("VatReturns", [("CompanyId", "Companies")]),
        ("TaxLossCarryForwards", [("CompanyId", "Companies")]),
        ("TaxLossApplications", [("CompanyId", "Companies"), ("TaxLossCarryForwardId", "TaxLossCarryForwards")]),
        ("TaxResearchDevelopmentExpenses", [("CompanyId", "Companies")]),
        ("TaxDifferences", [("CompanyId", "Companies")]),
        ("TaxDifferenceReversals", [("CompanyId", "Companies"), ("TaxDifferenceId", "TaxDifferences")]),
        ("RetentionRecords", [("CompanyId", "Companies")]),
        ("PayrollRuns", [("CompanyId", "Companies"), ("JournalEntryId", "JournalEntries")]),
        ("Payslips", [("PayrollRunId", "PayrollRuns"), ("EmployeeId", "Employees")]),
        ("AuditLog", [("CompanyId", "Companies")]),
    };

    public sealed record CompanyFileInfo(string Name, string Eik);

    /// <summary>Global tables of the Regulatory Intelligence Center, children first.</summary>
    internal static readonly string[] RegulatoryTables =
    [
        "RegulatoryAffectedModules", "RegulatoryNotifications", "RegulatoryChangeProposals", "RegulatoryFindings",
        "RegulatoryAnalyses", "RegulatoryRules", "RegulatoryDocuments", "GazetteIssues", "RegulatoryMonitorRuns", "RegulatoryJournal", "RegulatorySourceStates", "NomenclatureDatasets",
    ];

    // ---------- Full backup ----------

    /// <summary>Copies the whole database (all companies and users), safe while the program is open.</summary>
    public static void BackupAll(string databasePath, string targetPath)
    {
        if (File.Exists(targetPath)) File.Delete(targetPath);
        using var source = Open(databasePath);
        using var target = Open(targetPath);
        source.BackupDatabase(target);
    }

    /// <summary>
    /// Replaces the whole database with a full backup. The current data is first saved next to the database
    /// (accai-before-restore-*.db); that path is returned. The caller must restart, since users change too.
    /// </summary>
    public static string RestoreAll(string backupPath, string databasePath)
    {
        var work = PrepareCopy(backupPath);
        try
        {
            using (var check = Open(work))
            {
                if (Scalar(check, "SELECT COUNT(*) FROM Users") == 0)
                    throw new ValidationFailedException(new[] { "Файлът не е пълно архивно копие (няма потребители). За една фирма използвайте „Импорт на фирма“." });
            }
            var safety = Path.Combine(Path.GetDirectoryName(databasePath)!, $"accai-before-restore-{DateTime.Now:yyyyMMdd-HHmmss}.db");
            BackupAll(databasePath, safety);
            SqliteConnection.ClearAllPools();
            using var source = Open(work);
            using var target = Open(databasePath);
            source.BackupDatabase(target);
            return safety;
        }
        finally { Delete(work); }
    }

    // ---------- One company ----------

    /// <summary>Writes one company with all of its data to a file. Users and other companies are left out.</summary>
    public static void ExportCompany(string databasePath, int companyId, string targetPath)
    {
        BackupAll(databasePath, targetPath);
        using (var c = Open(targetPath))
        {
            Exec(c, "PRAGMA foreign_keys = OFF");
            using var tx = c.BeginTransaction();
            DeleteCompanies(c, tx, "<>", companyId);
            Exec(c, "DELETE FROM Users", tx);
            Exec(c, "DELETE FROM AuditLog WHERE CompanyId IS NULL", tx);
            // Regulatory data is the server's, not the company's: it is never written into a company file.
            foreach (var t in RegulatoryTables) Exec(c, $"DELETE FROM \"{t}\"", tx);
            tx.Commit();
            Exec(c, "VACUUM");
        }
        SqliteConnection.ClearPool(new SqliteConnection(ConnectionString(targetPath)));
    }

    /// <summary>Reads the company name and EIK from a company file without importing it.</summary>
    public static CompanyFileInfo ReadCompanyFile(string path)
    {
        var work = PrepareCopy(path);
        try
        {
            using var c = Open(work);
            return SingleCompany(c);
        }
        finally { Delete(work); }
    }

    /// <summary>Id of the company with this EIK in the database, or null.</summary>
    public static int? FindCompany(string databasePath, string eik)
    {
        using var c = Open(databasePath);
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT Id FROM Companies WHERE Eik = $eik";
        cmd.Parameters.AddWithValue("$eik", eik);
        return cmd.ExecuteScalar() is long id ? (int)id : null;
    }

    /// <summary>
    /// Imports a company file as a new company and returns its id. With <paramref name="replaceCompanyId"/>
    /// that company and all its data are deleted first, in the same transaction.
    /// </summary>
    public static int ImportCompany(string databasePath, string companyFile, int? replaceCompanyId = null)
    {
        var work = PrepareCopy(companyFile);
        try
        {
            ValidateContents(work);
            using var src = Open(work);
            var info = SingleCompany(src);
            using var dst = Open(databasePath);
            Exec(dst, "PRAGMA foreign_keys = OFF");
            using var tx = dst.BeginTransaction();
            if (replaceCompanyId is { } replaced) DeleteCompanies(dst, tx, "=", replaced);
            else if (Scalar(dst, "SELECT COUNT(*) FROM Companies WHERE Eik = $p", tx, info.Eik) > 0)
                throw new ValidationFailedException(new[] { $"Фирма с ЕИК {info.Eik} вече съществува." });

            var maps = new Dictionary<string, Dictionary<long, long>>();
            var done = new HashSet<string>();
            var later = new List<(string Table, long NewId, string Column, string Target, long OldValue)>();
            foreach (var (table, refs) in Plan)
            {
                var map = maps[table] = new();
                var dstColumns = Columns(dst, table, tx).ToHashSet();
                if (dstColumns.Count == 0)
                    throw new InvalidOperationException($"Таблица {table} липсва в базата данни. Базата не е обновена до текущата схема.");
                var srcColumns = Columns(src, table);
                // The copy was migrated to the current schema, so a missing table means the file is damaged.
                if (srcColumns.Count == 0)
                    throw new ValidationFailedException(new[] { $"Повреден файл: липсва таблица {table}." });
                var columns = srcColumns.Where(c => c != "Id" && dstColumns.Contains(c)).ToList();
                using var read = src.CreateCommand();
                read.CommandText = SelectSql(table, columns);
                using var reader = read.ExecuteReader();
                using var insert = dst.CreateCommand();
                insert.Transaction = tx;
                insert.CommandText = InsertSql(table, columns);
                var ps = columns.Select((_, i) => insert.Parameters.AddWithValue("$p" + i, DBNull.Value)).ToList();
                var pending = new List<(int Index, string Column, string Target, long Old)>();
                while (reader.Read())
                {
                    pending.Clear();
                    for (var i = 0; i < columns.Count; i++)
                    {
                        var value = reader.GetValue(i + 1);
                        var r = refs.FirstOrDefault(x => x.Column == columns[i]);
                        if (r.Column != null && value is long old)
                        {
                            if (done.Contains(r.Target) && r.Target != table)
                                value = maps[r.Target].TryGetValue(old, out var mapped) ? mapped
                                    : throw new ValidationFailedException(new[] { $"Повреден файл: {table}.{r.Column} = {old} сочи към липсващ запис." });
                            else { pending.Add((i, r.Column, r.Target, old)); value = DBNull.Value; }
                        }
                        ps[i].Value = value;
                    }
                    var newId = (long)insert.ExecuteScalar()!;
                    map[reader.GetInt64(0)] = newId;
                    foreach (var p in pending) later.Add((table, newId, p.Column, p.Target, p.Old));
                }
                done.Add(table);
            }

            foreach (var l in later)
            {
                if (!maps[l.Target].TryGetValue(l.OldValue, out var mapped)) continue; // a dangling optional link is dropped
                using var cmd = dst.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = $"UPDATE {Q(l.Table)} SET {Q(l.Column)} = $v WHERE Id = $id";
                cmd.Parameters.AddWithValue("$v", mapped);
                cmd.Parameters.AddWithValue("$id", l.NewId);
                cmd.ExecuteNonQuery();
            }

            using (var check = dst.CreateCommand())
            {
                check.Transaction = tx;
                check.CommandText = "PRAGMA foreign_key_check";
                using var bad = check.ExecuteReader();
                if (bad.Read()) throw new ValidationFailedException(new[] { $"Импортът е спрян: нарушена връзка в таблица {bad.GetString(0)}." });
            }
            tx.Commit();
            return (int)maps["Companies"].Values.Single();
        }
        finally { Delete(work); }
    }

    // ---------- Delete ----------

    /// <summary>
    /// Deletes one company and all its data. It is first exported to an .accai file next to the database;
    /// that path is returned so the user can import it back.
    /// </summary>
    public static string DeleteCompany(string databasePath, int companyId)
    {
        var safety = SafetyPath(databasePath, $"deleted-company-{companyId}", ".accai");
        ExportCompany(databasePath, companyId, safety);
        using var c = Open(databasePath);
        Exec(c, "PRAGMA foreign_keys = OFF");
        using var tx = c.BeginTransaction();
        DeleteCompanies(c, tx, "=", companyId);
        tx.Commit();
        return safety;
    }

    /// <summary>
    /// Deletes every company and its data; users stay so they can still sign in. A full backup is saved
    /// next to the database first and its path returned.
    /// </summary>
    public static string ClearAll(string databasePath)
    {
        var safety = SafetyPath(databasePath, "before-clear", ".db");
        BackupAll(databasePath, safety);
        using var c = Open(databasePath);
        Exec(c, "PRAGMA foreign_keys = OFF");
        using (var tx = c.BeginTransaction())
        {
            DeleteCompanies(c, tx, ">", 0);
            Exec(c, "DELETE FROM AuditLog", tx);
            tx.Commit();
        }
        Exec(c, "VACUUM");
        return safety;
    }

    private static string SafetyPath(string databasePath, string what, string extension) =>
        Path.Combine(Path.GetDirectoryName(databasePath)!, $"accai-{what}-{DateTime.Now:yyyyMMdd-HHmmss}{extension}");

    // ---------- helpers ----------

    /// <summary>Copies a backup to a temp file and upgrades it to the current schema, so the original is never changed.</summary>
    internal static string PrepareCopy(string path)
    {
        var work = Path.Combine(Path.GetTempPath(), $"accai-import-{Guid.NewGuid():N}.db");
        try
        {
            using (var src = Open(path, readOnly: true))
            {
                if (Scalar(src, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'Companies'") == 0)
                    throw new ValidationFailedException(new[] { "Файлът не е архив на AccAI." });
                using var dst = Open(work);
                src.BackupDatabase(dst);
            }
            using (var db = new AccAIDbContext(Database.SqliteOptions(work))) Database.Migrate(db);
            SqliteConnection.ClearAllPools();
            return work;
        }
        catch (SqliteException)
        {
            Delete(work);
            throw new ValidationFailedException(new[] { "Файлът не може да бъде прочетен като архив на AccAI." });
        }
    }

    /// <summary>
    /// Business rules a file must meet before any of it is imported: a damaged or hand-edited tax difference register
    /// (reversals above the original amount, links to missing rows, invalid amounts) is refused as a whole.
    /// </summary>
    internal static void ValidateContents(string workPath)
    {
        using var db = new AccAIDbContext(new DbContextOptionsBuilder<AccAIDbContext>()
            .UseSqlite(new SqliteConnectionStringBuilder { DataSource = workPath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()).Options);
        var errors = TaxDifferenceRegisterValidator.StructuralErrors(
            db.TaxDifferences.AsNoTracking().ToList(), db.TaxDifferenceReversals.AsNoTracking().ToList());
        if (errors.Count > 0)
            throw new ValidationFailedException(new[] { "Повреден файл: регистърът на данъчните разлики е невалиден. Нищо не е импортирано." }.Concat(errors).ToList());
    }

    internal static CompanyFileInfo SingleCompany(SqliteConnection c)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT Name, Eik FROM Companies";
        using var r = cmd.ExecuteReader();
        if (!r.Read()) throw new ValidationFailedException(new[] { "Във файла няма фирма." });
        var info = new CompanyFileInfo(r.GetString(0), r.GetString(1));
        if (r.Read()) throw new ValidationFailedException(new[] { "Файлът съдържа няколко фирми. Използвайте „Възстанови всички фирми“." });
        return info;
    }

    /// <summary>Deletes the rows of the companies matching "Id {op} id" in every table, children included.</summary>
    private static void DeleteCompanies(SqliteConnection c, SqliteTransaction tx, string op, long id)
    {
        var tables = new List<string>();
        using (var cmd = c.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' AND name NOT LIKE '__EF%'";
            using var r = cmd.ExecuteReader();
            while (r.Read()) tables.Add(r.GetString(0));
        }
        foreach (var t in tables.Where(t => t != "Companies" && Columns(c, t, tx).Contains("CompanyId")))
            Exec(c, $"DELETE FROM {Q(t)} WHERE CompanyId {op} {id}", tx);
        Exec(c, $"DELETE FROM Companies WHERE Id {op} {id}", tx);
        foreach (var (table, column, parent) in Children)
            Exec(c, $"DELETE FROM {Q(table)} WHERE {Q(column)} NOT IN (SELECT Id FROM {Q(parent)})", tx);
    }

    private static string ConnectionString(string path, bool readOnly = false) =>
        new SqliteConnectionStringBuilder { DataSource = path, Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate, Pooling = false }.ToString();

    internal static SqliteConnection Open(string path, bool readOnly = false)
    {
        var c = new SqliteConnection(ConnectionString(path, readOnly));
        c.Open();
        return c;
    }

    private static List<string> Columns(SqliteConnection c, string table, SqliteTransaction? tx = null)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"PRAGMA table_info({Q(table)})";
        using var r = cmd.ExecuteReader();
        var list = new List<string>();
        while (r.Read()) list.Add(r.GetString(1));
        return list;
    }

    private static void Exec(SqliteConnection c, string sql, SqliteTransaction? tx = null)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static long Scalar(SqliteConnection c, string sql, SqliteTransaction? tx = null, object? p = null)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        if (p != null) cmd.Parameters.AddWithValue("$p", p);
        return (long)cmd.ExecuteScalar()!;
    }

    /// <summary>SELECT of the id and the given columns; valid also when no other column is copied.</summary>
    internal static string SelectSql(string table, IReadOnlyList<string> columns) =>
        columns.Count == 0
            ? $"SELECT Id FROM {Q(table)}"
            : $"SELECT Id, {string.Join(", ", columns.Select(Q))} FROM {Q(table)}";

    /// <summary>INSERT of the given columns returning the new id; DEFAULT VALUES when there are none.</summary>
    internal static string InsertSql(string table, IReadOnlyList<string> columns) =>
        columns.Count == 0
            ? $"INSERT INTO {Q(table)} DEFAULT VALUES; SELECT last_insert_rowid();"
            : $"INSERT INTO {Q(table)} ({string.Join(", ", columns.Select(Q))}) VALUES ({string.Join(", ", columns.Select((_, i) => "$p" + i))}); SELECT last_insert_rowid();";

    private static string Q(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";

    internal static void Delete(string path)
    {
        SqliteConnection.ClearAllPools();
        try { File.Delete(path); } catch (IOException) { }
    }
}
