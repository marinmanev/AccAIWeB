using System.Security.Cryptography;
using System.Text.Json;
using AccAI.Core.Archiving;
using AccAI.Core.Entities;
using AccAI.Data.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Data.Backup;

public sealed record TableCount(string Table, int Rows);

/// <summary>What an .accai file holds: company, row counts per table, hash and retention dates.</summary>
public sealed record CompanyFileReport(
    string Name,
    string Eik,
    string Sha256,
    long Bytes,
    IReadOnlyList<TableCount> Tables,
    IReadOnlyList<RetentionNote> Retention)
{
    public int TotalRows => Tables.Sum(t => t.Rows);
}

public static partial class CompanyTransfer
{
    public static string Sha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    /// <summary>Row counts of one company, table by table in the copy order, plus its audit rows.</summary>
    public static async Task<IReadOnlyList<TableCount>> CountsAsync(AccAIDbContext db, int companyId)
    {
        var rows = Read(db, companyId);
        var list = DataTransfer.Plan.Where(p => p.Table != "AuditLog")
            .Select(p => new TableCount(p.Table, rows[p.Table].Count)).ToList();
        list.Add(new TableCount("AuditLog", await db.AuditLog.CountAsync(a => a.CompanyId == companyId)));
        return list;
    }

    private static async Task<IReadOnlyList<RetentionNote>> RetentionAsync(AccAIDbContext db, int companyId)
    {
        var payroll = await db.PayrollRuns.Where(r => r.CompanyId == companyId).Select(r => (int?)r.Year).MaxAsync();
        // Registers exist for every fiscal year with posted entries; the last such year sets the date.
        var lastEntry = await db.JournalEntries.Where(j => j.CompanyId == companyId).Select(j => (DateOnly?)j.Date).MaxAsync();
        var accounting = lastEntry?.Year;
        return RetentionRules.For(payroll, accounting);
    }

    /// <summary>
    /// Opens an .accai file in a temporary copy, checks that it is a readable AccAI company file with a valid
    /// tax difference register, and reports what it holds. Throws <see cref="ValidationFailedException"/> when not.
    /// </summary>
    public static async Task<CompanyFileReport> InspectAsync(byte[] file)
    {
        var upload = Path.Combine(Path.GetTempPath(), $"accai-inspect-{Guid.NewGuid():N}.accai");
        await File.WriteAllBytesAsync(upload, file);
        string? work = null;
        try
        {
            work = DataTransfer.PrepareCopy(upload);
            DataTransfer.ValidateContents(work);
            await using var ctx = new AccAIDbContext(new DbContextOptionsBuilder<AccAIDbContext>()
                .UseSqlite(new SqliteConnectionStringBuilder { DataSource = work, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()).Options);
            var companies = await ctx.Companies.AsNoTracking().ToListAsync();
            if (companies.Count != 1) throw new ValidationFailedException(["Файлът трябва да съдържа точно една фирма."]);
            var company = companies[0];
            return new CompanyFileReport(company.Name, company.Eik, Sha256(file), file.LongLength,
                await CountsAsync(ctx, company.Id), await RetentionAsync(ctx, company.Id));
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

    /// <summary>Differences between an archive and the company as it is now. Empty when the archive is complete.</summary>
    public static async Task<List<string>> CompareAsync(AccAIDbContext db, int companyId, CompanyFileReport report)
    {
        var company = await db.Companies.AsNoTracking().SingleOrDefaultAsync(c => c.Id == companyId)
                      ?? throw new ValidationFailedException(["Фирмата не е намерена."]);
        var errors = new List<string>();
        if (company.Eik != report.Eik)
            errors.Add($"Архивът е на фирма с ЕИК {report.Eik}, а се изтрива фирма с ЕИК {company.Eik}.");
        var live = (await CountsAsync(db, companyId)).ToDictionary(t => t.Table, t => t.Rows);
        var archived = report.Tables.ToDictionary(t => t.Table, t => t.Rows);
        foreach (var (table, rows) in live)
        {
            archived.TryGetValue(table, out var inArchive);
            if (inArchive != rows)
                errors.Add($"{company.Name}: таблица {table} има {rows} записа, а в архива – {inArchive}. Изтеглете нов архив.");
        }
        return errors;
    }

    /// <summary>A fresh archive of the company, already inspected and compared with the live data.</summary>
    public static async Task<(byte[] File, CompanyFileReport Report)> ExportVerifiedAsync(AccAIDbContext db, int companyId)
    {
        var bytes = await ExportAsync(db, companyId);
        var report = await InspectAsync(bytes);
        var errors = await CompareAsync(db, companyId, report);
        if (errors.Count > 0)
            throw new ValidationFailedException(new[] { "Архивът не съвпада с данните на фирмата." }.Concat(errors).ToList());
        return (bytes, report);
    }

    /// <summary>
    /// Deletes a company only when <paramref name="archive"/> is a readable .accai file of the same company with
    /// exactly the rows it has now. Leaves an office-level audit row (name, ЕИК, archive SHA-256, row counts),
    /// which outlives the company's own trail.
    /// </summary>
    public static async Task<CompanyFileReport> DeleteVerifiedAsync(AccAIDbContext db, int companyId, byte[]? archive)
    {
        if (archive is null || archive.Length == 0)
            throw new ValidationFailedException(["Фирмата не е изтрита: няма потвърден архив."]);
        var report = await InspectAsync(archive);
        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            if (await db.RetentionRecords.AnyAsync(r => r.CompanyId == companyId && r.LegalHold))
                throw new ValidationFailedException(["Фирмата не е изтрита: има законово задържане (проверка, ревизия или съдебно производство) в регистъра за съхранение."]);
            var errors = await CompareAsync(db, companyId, report);
            if (errors.Count > 0)
                throw new ValidationFailedException(new[] { "Фирмата не е изтрита: архивът не съвпада с текущите данни." }.Concat(errors).ToList());
            var company = await db.Companies.AsNoTracking().SingleAsync(c => c.Id == companyId);
            await DeleteAsync(db, companyId);
            AddArchiveAudit(db, "Deleted", company, report);
            await db.SaveChangesWithoutAuditAsync();
            await tx.CommitAsync();
        });
        db.ChangeTracker.Clear();
        return report;
    }

    private static void AddArchiveAudit(AccAIDbContext db, string action, Company company, CompanyFileReport report) =>
        db.AuditLog.Add(new AuditEntry
        {
            TimestampUtc = DateTime.UtcNow,
            UserName = db.CurrentUserName,
            CompanyId = null,
            EntityType = nameof(Company),
            EntityId = company.Id.ToString(),
            Action = action,
            Changes = JsonSerializer.Serialize(new
            {
                company.Name,
                company.Eik,
                ArchiveSha256 = report.Sha256,
                ArchiveBytes = report.Bytes,
                Rows = report.Tables.Where(t => t.Rows > 0).ToDictionary(t => t.Table, t => t.Rows),
            }, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }),
        });
}
