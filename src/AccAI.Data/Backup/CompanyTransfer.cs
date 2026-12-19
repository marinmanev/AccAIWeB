using System.Reflection;
using AccAI.Core.Entities;
using AccAI.Data.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace AccAI.Data.Backup;

/// <summary>
/// Moves one company between any AccAI database (SQLite or PostgreSQL) and an .accai company file, the same
/// file the desktop program reads and writes. Works through the context it is given, so on the web the office
/// walls apply to every read and write.
/// </summary>
public static partial class CompanyTransfer
{
    private static readonly MethodInfo LoadByMethod = typeof(CompanyTransfer).GetMethod(nameof(LoadBy), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo LoadAllMethod = typeof(CompanyTransfer).GetMethod(nameof(LoadAll), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo DeleteByMethod = typeof(CompanyTransfer).GetMethod(nameof(DeleteBy), BindingFlags.NonPublic | BindingFlags.Static)!;

    private static IEntityType Entity(DbContext db, string table) =>
        db.Model.GetEntityTypes().Single(t => t.GetTableName() == table && !t.IsOwned());

    private static string? ParentColumn(string table) =>
        DataTransfer.Children.FirstOrDefault(c => c.Table == table).Column;

    private static List<object> LoadBy<T>(DbContext db, string column, List<int> ids) where T : class =>
        db.Set<T>().AsNoTracking().Where(e => ids.Contains(EF.Property<int>(e, column))).Cast<object>().ToList();

    private static List<object> LoadAll<T>(DbContext db) where T : class => db.Set<T>().AsNoTracking().Cast<object>().ToList();

    private static Task<int> DeleteBy<T>(DbContext db, string column, List<int> ids) where T : class =>
        db.Set<T>().Where(e => ids.Contains(EF.Property<int>(e, column))).ExecuteDeleteAsync();

    private static object? Get(IEntityType t, object row, string column) => t.FindProperty(column)!.PropertyInfo!.GetValue(row);

    private static void Set(IEntityType t, object row, string column, object? value) => t.FindProperty(column)!.PropertyInfo!.SetValue(row, value);

    /// <summary>Every row of the company, table by table in the copy order. Child rows are found through their parents.</summary>
    private static Dictionary<string, List<object>> Read(DbContext db, int companyId)
    {
        var rows = new Dictionary<string, List<object>>();
        foreach (var (table, _) in DataTransfer.Plan)
        {
            if (table == "AuditLog") continue;
            var t = Entity(db, table);
            var parent = DataTransfer.Children.FirstOrDefault(c => c.Table == table);
            List<object> list;
            if (table == "Companies") list = (List<object>)LoadByMethod.MakeGenericMethod(t.ClrType).Invoke(null, [db, "Id", new List<int> { companyId }])!;
            else if (parent.Table != null)
            {
                var pt = Entity(db, parent.Parent);
                var parentIds = rows[parent.Parent].Select(r => (int)Get(pt, r, "Id")!).ToList();
                list = (List<object>)LoadByMethod.MakeGenericMethod(t.ClrType).Invoke(null, [db, parent.Column, parentIds])!;
            }
            else list = (List<object>)LoadByMethod.MakeGenericMethod(t.ClrType).Invoke(null, [db, "CompanyId", new List<int> { companyId }])!;
            rows[table] = list;
        }
        return rows;
    }

    /// <summary>Writes the company to an .accai file (a SQLite database with only this company) and returns its bytes.</summary>
    public static async Task<byte[]> ExportAsync(AccAIDbContext source, int companyId)
    {
        if (!await source.Companies.AnyAsync(c => c.Id == companyId)) throw new ValidationFailedException(["Фирмата не е намерена."]);
        var rows = Read(source, companyId);
        var audit = await source.AuditLog.AsNoTracking().Where(a => a.CompanyId == companyId).ToListAsync();
        var path = Path.Combine(Path.GetTempPath(), $"accai-export-{Guid.NewGuid():N}.accai");
        try
        {
            await using (var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()))
            {
                await conn.OpenAsync();
                await using (var target = new AccAIDbContext(new DbContextOptionsBuilder<AccAIDbContext>().UseSqlite(conn).Options))
                {
                    Database.Migrate(target);
                    await target.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = OFF");
                    foreach (var (table, _) in DataTransfer.Plan)
                    {
                        if (table == "AuditLog") continue;
                        foreach (var row in rows[table])
                        {
                            if (row is Company c) c.OfficeId = null;
                            target.Add(row);
                        }
                        // Copies are not changes to the books, so they add no audit rows; the company's own trail is copied below.
                        await target.SaveChangesWithoutAuditAsync();
                        target.ChangeTracker.Clear();
                    }
                    foreach (var a in audit) a.OfficeId = null;
                    target.AuditLog.AddRange(audit);
                    await target.SaveChangesWithoutAuditAsync();
                }
                await using var vacuum = conn.CreateCommand();
                vacuum.CommandText = "VACUUM";
                await vacuum.ExecuteNonQueryAsync();
            }
            return await File.ReadAllBytesAsync(path);
        }
        finally { DataTransfer.Delete(path); }
    }

    /// <summary>Name and ЕИК of the company in an .accai file.</summary>
    public static DataTransfer.CompanyFileInfo ReadInfo(byte[] file)
    {
        var path = Path.Combine(Path.GetTempPath(), $"accai-upload-{Guid.NewGuid():N}.accai");
        File.WriteAllBytes(path, file);
        try { return DataTransfer.ReadCompanyFile(path); }
        finally { DataTransfer.Delete(path); }
    }

    /// <summary>
    /// Adds the company in an .accai file to the database with new ids and returns its id. With
    /// <paramref name="replaceCompanyId"/> that company is deleted first, in the same transaction, and only when
    /// <paramref name="replacedCompanyArchive"/> is a complete archive of it as it is now.
    /// </summary>
    public static async Task<int> ImportAsync(AccAIDbContext target, byte[] file, int? replaceCompanyId = null, byte[]? replacedCompanyArchive = null)
    {
        CompanyFileReport? replacedReport = null;
        if (replaceCompanyId is not null)
        {
            if (replacedCompanyArchive is null || replacedCompanyArchive.Length == 0)
                throw new ValidationFailedException(["Фирмата не е заменена: няма архив на текущите ѝ данни."]);
            replacedReport = await InspectAsync(replacedCompanyArchive);
        }
        var upload = Path.Combine(Path.GetTempPath(), $"accai-upload-{Guid.NewGuid():N}.accai");
        await File.WriteAllBytesAsync(upload, file);
        string? work = null;
        try
        {
            work = DataTransfer.PrepareCopy(upload);
            DataTransfer.ValidateContents(work);
            DataTransfer.CompanyFileInfo info;
            using (var c = DataTransfer.Open(work, readOnly: true)) info = DataTransfer.SingleCompany(c);

            await using var source = new AccAIDbContext(new DbContextOptionsBuilder<AccAIDbContext>()
                .UseSqlite(new SqliteConnectionStringBuilder { DataSource = work, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()).Options);
            var strategy = target.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(async () =>
            {
                await using var tx = await target.Database.BeginTransactionAsync();
                if (replaceCompanyId is { } replaced)
                {
                    var errors = await CompareAsync(target, replaced, replacedReport!);
                    if (errors.Count > 0)
                        throw new ValidationFailedException(new[] { "Фирмата не е заменена: архивът не съвпада с текущите ѝ данни." }.Concat(errors).ToList());
                    var old = await target.Companies.AsNoTracking().SingleAsync(c => c.Id == replaced);
                    await DeleteAsync(target, replaced);
                    AddArchiveAudit(target, "Replaced", old, replacedReport!);
                }
                else if (await target.Companies.AnyAsync(c => c.Eik == info.Eik))
                    throw new ValidationFailedException([$"Фирма с ЕИК {info.Eik} вече съществува."]);

                var maps = new Dictionary<string, Dictionary<long, object>>();
                var done = new HashSet<string>();
                var later = new List<(IEntityType Type, object Row, string Column, string Target, int Old)>();
                foreach (var (table, refs) in DataTransfer.Plan)
                {
                    if (table == "AuditLog") continue;
                    var t = Entity(target, table);
                    var rows = (List<object>)LoadAllMethod.MakeGenericMethod(t.ClrType).Invoke(null, [source])!;
                    var added = new List<(long Old, object Row)>();
                    foreach (var row in rows)
                    {
                        // Stock movements have long ids, every other table int ids.
                        var oldId = Convert.ToInt64(Get(t, row, "Id"));
                        Set(t, row, "Id", Convert.ChangeType(0, t.FindProperty("Id")!.ClrType));
                        if (row is Company company) company.OfficeId = target.OfficeId;
                        foreach (var (column, targetTable) in refs)
                        {
                            if (Get(t, row, column) is not int old) continue;
                            if (done.Contains(targetTable) && targetTable != table)
                            {
                                if (!maps[targetTable].TryGetValue(old, out var mapped))
                                    throw new ValidationFailedException([$"Повреден файл: {table}.{column} = {old} сочи към липсващ запис."]);
                                Set(t, row, column, Get(Entity(target, targetTable), mapped, "Id"));
                            }
                            else
                            {
                                later.Add((t, row, column, targetTable, old));
                                Set(t, row, column, null);
                            }
                        }
                        target.Add(row);
                        added.Add((oldId, row));
                    }
                    await target.SaveChangesWithoutAuditAsync();
                    maps[table] = added.ToDictionary(a => a.Old, a => a.Row);
                    done.Add(table);
                }

                foreach (var l in later)
                {
                    // A dangling optional link is dropped, as in the desktop program.
                    if (maps[l.Target].TryGetValue(l.Old, out var mapped)) Set(l.Type, l.Row, l.Column, Get(Entity(target, l.Target), mapped, "Id"));
                }
                await target.SaveChangesWithoutAuditAsync();

                var companyId = (int)Get(Entity(target, "Companies"), maps["Companies"].Values.Single(), "Id")!;
                var audit = await source.AuditLog.AsNoTracking().Where(a => a.CompanyId != null).ToListAsync();
                foreach (var a in audit)
                {
                    a.Id = 0;
                    a.CompanyId = companyId;
                    a.OfficeId = target.OfficeId;
                }
                target.AuditLog.AddRange(audit);
                await target.SaveChangesWithoutAuditAsync();
                await tx.CommitAsync();
                target.ChangeTracker.Clear();
                return companyId;
            });
        }
        catch (SqliteException)
        {
            throw new ValidationFailedException(["Файлът не може да бъде прочетен като архив на AccAI."]);
        }
        finally
        {
            DataTransfer.Delete(upload);
            if (work != null) DataTransfer.Delete(work);
            SqliteConnection.ClearAllPools();
        }
    }

    /// <summary>
    /// Deletes a company and all of its rows, children first, in one transaction. Internal: callers outside the
    /// data layer must use <see cref="DeleteVerifiedAsync"/>, which refuses to delete without a verified archive.
    /// </summary>
    internal static async Task DeleteAsync(AccAIDbContext db, int companyId)
    {
        if (db.Database.CurrentTransaction != null) { await DeleteRowsAsync(db, companyId); return; }
        await using var tx = await db.Database.BeginTransactionAsync();
        await DeleteRowsAsync(db, companyId);
        await tx.CommitAsync();
    }

    private static async Task DeleteRowsAsync(AccAIDbContext db, int companyId)
    {
        if (!await db.Companies.AnyAsync(c => c.Id == companyId)) throw new ValidationFailedException(["Фирмата не е намерена."]);
        var ids = new List<int> { companyId };
        // Parent ids of the child tables, read before anything is deleted.
        var parentIds = new Dictionary<string, List<int>>();
        foreach (var (table, column, parent) in DataTransfer.Children)
        {
            var pt = Entity(db, parent);
            parentIds[table] = ((List<object>)LoadByMethod.MakeGenericMethod(pt.ClrType).Invoke(null, [db, "CompanyId", ids])!)
                .Select(r => (int)Get(pt, r, "Id")!).ToList();
        }
        // Sub-accounts point at their parents with a restricting key, so unlink them first.
        await db.Accounts.Where(a => a.CompanyId == companyId).ExecuteUpdateAsync(s => s.SetProperty(a => a.ParentId, (int?)null));
        foreach (var (table, _) in DataTransfer.Plan.Reverse())
        {
            if (table == "AuditLog")
            {
                await db.AuditLog.Where(a => a.CompanyId == companyId).ExecuteDeleteAsync();
                continue;
            }
            var t = Entity(db, table);
            if (ParentColumn(table) is { } column)
                await (Task<int>)DeleteByMethod.MakeGenericMethod(t.ClrType).Invoke(null, [db, column, parentIds[table]])!;
            else
                await (Task<int>)DeleteByMethod.MakeGenericMethod(t.ClrType).Invoke(null, [db, table == "Companies" ? "Id" : "CompanyId", ids])!;
        }
    }
}
