using System.IO.Compression;
using System.Text;
using System.Text.Json;
using AccAI.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Data.Backup;

/// <summary>
/// Everything an office keeps on the web, as one ZIP (for GDPR access and portability requests),
/// and closing an office with all its data. Both work through an office-scoped context.
/// </summary>
public sealed record OfficeArchiveCompany(string Entry, CompanyFileReport Report);

/// <summary>Result of checking an office archive against the office as it is now.</summary>
public sealed record OfficeArchiveReport(
    string Sha256,
    long Bytes,
    int Users,
    int AuditRows,
    IReadOnlyList<OfficeArchiveCompany> Companies,
    IReadOnlyList<string> Errors)
{
    public bool IsValid => Errors.Count == 0;
}

public static class OfficeTransfer
{
    private static void RequireOffice(AccAIDbContext db)
    {
        if (db.OfficeId is null or < 0) throw new InvalidOperationException("Needs a context scoped to one office.");
    }

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public const string ManifestEntry = "manifest.json";

    private sealed record ManifestFile(string Name, string Sha256, long Bytes);
    private sealed record ManifestCompany(string Entry, string Name, string Eik);
    private sealed record Manifest(int Format, DateTime CreatedUtc, string OfficeName, int Users, int AuditRows,
        List<ManifestCompany> Companies, List<ManifestFile> Files);

    /// <summary>
    /// A ZIP with office.json (office, users without passwords, audit log), one .accai file per company and
    /// manifest.json with the SHA-256 of every other entry, so the archive can be verified before anything is deleted.
    /// </summary>
    public static async Task<byte[]> ExportAsync(AccAIDbContext db)
    {
        RequireOffice(db);
        var office = await db.Offices.AsNoTracking().SingleAsync();
        var users = await db.Users.AsNoTracking().OrderBy(u => u.UserName)
            .Select(u => new { u.UserName, u.FullName, Role = u.Role.ToString(), u.IsActive }).ToListAsync();
        var audit = await db.AuditLog.AsNoTracking().OrderBy(a => a.Id)
            .Select(a => new { a.TimestampUtc, a.UserName, a.CompanyId, a.EntityType, a.EntityId, a.Action, a.Changes }).ToListAsync();
        var companies = await db.Companies.AsNoTracking().OrderBy(c => c.Name).Select(c => new { c.Id, c.Name, c.Eik }).ToListAsync();
        var created = DateTime.UtcNow;

        var entries = new List<(string Name, byte[] Bytes)>();
        var json = JsonSerializer.Serialize(new
        {
            Office = new { office.Name, office.CreatedUtc, HasOwnAssistantKey = office.AssistantKeyProtected != null },
            ExportedUtc = created,
            Users = users,
            Companies = companies,
            AuditLog = audit,
        }, Json);
        entries.Add(("office.json", Encoding.UTF8.GetBytes(json)));

        var manifestCompanies = new List<ManifestCompany>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in companies)
        {
            var name = Safe($"{c.Name} {c.Eik}");
            while (!used.Add(name)) name += "_";
            var entry = $"companies/{name}.accai";
            entries.Add((entry, await CompanyTransfer.ExportAsync(db, c.Id)));
            manifestCompanies.Add(new ManifestCompany(entry, c.Name, c.Eik));
        }
        var manifest = new Manifest(1, created, office.Name, users.Count, audit.Count, manifestCompanies,
            entries.Select(e => new ManifestFile(e.Name, CompanyTransfer.Sha256(e.Bytes), e.Bytes.LongLength)).ToList());

        using var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, bytes) in entries)
            {
                await using var w = archive.CreateEntry(name, name.EndsWith(".accai") ? CompressionLevel.Fastest : CompressionLevel.Optimal).Open();
                await w.WriteAsync(bytes);
            }
            await using (var w = archive.CreateEntry(ManifestEntry).Open())
                await w.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(manifest, Json)));
        }
        return zip.ToArray();
    }

    /// <summary>
    /// Opens an office archive and checks it against the office as it is now: the ZIP reads, every entry matches
    /// the SHA-256 in the manifest, every company file is a valid .accai file whose row counts equal the live
    /// data, every company of the office is in it exactly once, and the user and audit counts match.
    /// </summary>
    public static async Task<OfficeArchiveReport> VerifyAsync(AccAIDbContext db, byte[] zip)
    {
        RequireOffice(db);
        var errors = new List<string>();
        var reports = new List<OfficeArchiveCompany>();
        var sha = CompanyTransfer.Sha256(zip);
        OfficeArchiveReport Result(int users = 0, int audit = 0) => new(sha, zip.LongLength, users, audit, reports, errors);

        Dictionary<string, byte[]> files;
        try
        {
            using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
            files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (var e in archive.Entries)
            {
                using var ms = new MemoryStream();
                await using (var s = e.Open()) await s.CopyToAsync(ms);
                files[e.FullName] = ms.ToArray();
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            errors.Add("Файлът не е цял ZIP архив: " + ex.Message);
            return Result();
        }

        if (!files.TryGetValue(ManifestEntry, out var manifestBytes))
        {
            errors.Add("В архива липсва manifest.json; изтеглете нов архив.");
            return Result();
        }
        Manifest? manifest;
        try { manifest = JsonSerializer.Deserialize<Manifest>(manifestBytes); }
        catch (JsonException) { manifest = null; }
        if (manifest is null || manifest.Files is null || manifest.Companies is null)
        {
            errors.Add("manifest.json е повреден.");
            return Result();
        }

        foreach (var f in manifest.Files)
        {
            if (!files.TryGetValue(f.Name, out var bytes)) errors.Add($"Липсва файл от архива: {f.Name}.");
            else if (CompanyTransfer.Sha256(bytes) != f.Sha256) errors.Add($"Контролната сума на {f.Name} не съвпада: файлът е повреден или променен.");
        }
        foreach (var name in files.Keys.Where(n => n != ManifestEntry && manifest.Files.All(f => f.Name != n)))
            errors.Add($"Файлът {name} не е описан в manifest.json.");
        if (!files.ContainsKey("office.json")) errors.Add("В архива липсва office.json.");

        var liveCompanies = await db.Companies.AsNoTracking().Select(c => new { c.Id, c.Name, c.Eik }).ToListAsync();
        foreach (var mc in manifest.Companies)
        {
            if (!files.TryGetValue(mc.Entry, out var bytes)) continue;
            try
            {
                var report = await CompanyTransfer.InspectAsync(bytes);
                reports.Add(new OfficeArchiveCompany(mc.Entry, report));
                var live = liveCompanies.Where(c => c.Eik == report.Eik).ToList();
                if (live.Count == 0) errors.Add($"{mc.Entry}: фирма с ЕИК {report.Eik} не е в офиса.");
                else errors.AddRange(await CompanyTransfer.CompareAsync(db, live[0].Id, report));
            }
            catch (ValidationFailedException ex)
            {
                errors.Add($"{mc.Entry}: " + string.Join(" ", ex.Errors));
            }
        }
        foreach (var c in liveCompanies)
        {
            var count = reports.Count(r => r.Report.Eik == c.Eik);
            if (count == 0) errors.Add($"Фирма „{c.Name}“ (ЕИК {c.Eik}) липсва в архива.");
            else if (count > 1) errors.Add($"Фирма „{c.Name}“ (ЕИК {c.Eik}) е в архива {count} пъти.");
        }

        var users = await db.Users.CountAsync();
        var auditRows = await db.AuditLog.CountAsync();
        if (manifest.Users != users) errors.Add($"Потребители в офиса: {users}, в архива: {manifest.Users}. Изтеглете нов архив.");
        if (manifest.AuditRows != auditRows) errors.Add($"Записи в дневника на промените: {auditRows}, в архива: {manifest.AuditRows}. Изтеглете нов архив.");
        return Result(manifest.Users, manifest.AuditRows);
    }

    /// <summary>
    /// Deletes every company, user and audit row of the office, then the office itself, but only when
    /// <paramref name="archive"/> verifies against the office as it is at the moment of deletion.
    /// </summary>
    public static async Task<OfficeArchiveReport> DeleteAsync(AccAIDbContext db, byte[]? archive)
    {
        RequireOffice(db);
        var officeId = db.OfficeId!.Value;
        if (!await db.Offices.AnyAsync(o => o.Id == officeId)) throw new ValidationFailedException(["Офисът не е намерен."]);
        if (archive is null || archive.Length == 0)
            throw new ValidationFailedException(["Офисът не е закрит: няма потвърден архив на данните."]);
        OfficeArchiveReport? report = null;
        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            if (await db.RetentionRecords.AnyAsync(r => r.LegalHold))
                throw new ValidationFailedException(["Офисът не е закрит: фирма от офиса е под законово задържане в регистъра за съхранение."]);
            report = await VerifyAsync(db, archive);
            if (!report.IsValid)
                throw new ValidationFailedException(new[] { "Офисът не е закрит: архивът не е потвърден." }.Concat(report.Errors).ToList());
            foreach (var id in await db.Companies.Select(c => c.Id).ToListAsync())
                await CompanyTransfer.DeleteAsync(db, id);
            // Bulk deletes: no audit rows are written, so nothing points at the office afterwards.
            await db.AuditLog.Where(a => a.OfficeId == officeId).ExecuteDeleteAsync();
            await db.Users.Where(u => u.OfficeId == officeId).ExecuteDeleteAsync();
            await db.Offices.Where(o => o.Id == officeId).ExecuteDeleteAsync();
            await tx.CommitAsync();
        });
        return report!;
    }

    /// <summary>
    /// Restores the companies of an office archive into the current office. The archive is checked first
    /// (manifest hashes and every company file); nothing is imported if any company already exists here.
    /// If one import fails, the companies already restored by this call are removed again.
    /// Users are not restored: the archive holds no passwords.
    /// </summary>
    public static async Task<List<int>> RestoreCompaniesAsync(AccAIDbContext db, byte[] zip)
    {
        RequireOffice(db);
        var files = new Dictionary<string, byte[]>();
        Manifest? manifest;
        try
        {
            using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
            foreach (var e in archive.Entries)
            {
                using var ms = new MemoryStream();
                await using (var s = e.Open()) await s.CopyToAsync(ms);
                files[e.FullName] = ms.ToArray();
            }
            manifest = files.TryGetValue(ManifestEntry, out var m) ? JsonSerializer.Deserialize<Manifest>(m) : null;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or JsonException)
        {
            throw new ValidationFailedException(["Файлът не е цял архив на офис от AccAI."]);
        }
        if (manifest?.Files is null || manifest.Companies is null)
            throw new ValidationFailedException(["В архива липсва валиден manifest.json."]);
        var errors = new List<string>();
        foreach (var f in manifest.Files)
            if (!files.TryGetValue(f.Name, out var b) || CompanyTransfer.Sha256(b) != f.Sha256)
                errors.Add($"{f.Name}: липсва или контролната сума не съвпада.");
        var reports = new List<(string Entry, CompanyFileReport Report)>();
        foreach (var c in manifest.Companies)
        {
            if (!files.TryGetValue(c.Entry, out var bytes)) continue;
            try { reports.Add((c.Entry, await CompanyTransfer.InspectAsync(bytes))); }
            catch (ValidationFailedException ex) { errors.Add($"{c.Entry}: " + string.Join(" ", ex.Errors)); }
        }
        var existing = await db.Companies.Select(c => c.Eik).ToListAsync();
        foreach (var r in reports.Where(r => existing.Contains(r.Report.Eik)))
            errors.Add($"Фирма с ЕИК {r.Report.Eik} вече съществува в офиса.");
        if (errors.Count > 0) throw new ValidationFailedException(new[] { "Нищо не е възстановено." }.Concat(errors).ToList());

        var restored = new List<int>();
        try
        {
            foreach (var r in reports) restored.Add(await CompanyTransfer.ImportAsync(db, files[r.Entry]));
        }
        catch
        {
            foreach (var id in restored) await CompanyTransfer.DeleteAsync(db, id);
            throw;
        }
        return restored;
    }

    private static string Safe(string s)
    {
        var bad = Path.GetInvalidFileNameChars().Concat(['/', '\\', ':', '*', '?', '"', '<', '>', '|']).ToHashSet();
        var clean = new string(s.Select(ch => bad.Contains(ch) ? '_' : ch).ToArray()).Trim();
        return clean.Length == 0 ? "company" : clean;
    }
}
