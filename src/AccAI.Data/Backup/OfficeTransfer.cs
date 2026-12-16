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
public static class OfficeTransfer
{
    private static void RequireOffice(AccAIDbContext db)
    {
        if (db.OfficeId is null or < 0) throw new InvalidOperationException("Needs a context scoped to one office.");
    }

    /// <summary>A ZIP with office.json (office, users without passwords, audit log) and one .accai file per company.</summary>
    public static async Task<byte[]> ExportAsync(AccAIDbContext db)
    {
        RequireOffice(db);
        var office = await db.Offices.AsNoTracking().SingleAsync();
        var users = await db.Users.AsNoTracking().OrderBy(u => u.UserName)
            .Select(u => new { u.UserName, u.FullName, Role = u.Role.ToString(), u.IsActive }).ToListAsync();
        var audit = await db.AuditLog.AsNoTracking().OrderBy(a => a.Id)
            .Select(a => new { a.TimestampUtc, a.UserName, a.CompanyId, a.EntityType, a.EntityId, a.Action, a.Changes }).ToListAsync();
        var companies = await db.Companies.AsNoTracking().OrderBy(c => c.Name).Select(c => new { c.Id, c.Name, c.Eik }).ToListAsync();

        using var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
        {
            var json = JsonSerializer.Serialize(new
            {
                Office = new { office.Name, office.CreatedUtc, HasOwnAssistantKey = office.AssistantKeyProtected != null },
                ExportedUtc = DateTime.UtcNow,
                Users = users,
                Companies = companies,
                AuditLog = audit,
            }, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            await using (var w = archive.CreateEntry("office.json").Open()) await w.WriteAsync(Encoding.UTF8.GetBytes(json));

            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in companies)
            {
                var name = Safe($"{c.Name} {c.Eik}");
                while (!used.Add(name)) name += "_";
                var bytes = await CompanyTransfer.ExportAsync(db, c.Id);
                await using var w = archive.CreateEntry($"companies/{name}.accai", CompressionLevel.Fastest).Open();
                await w.WriteAsync(bytes);
            }
        }
        return zip.ToArray();
    }

    /// <summary>Deletes every company, user and audit row of the office, then the office itself.</summary>
    public static async Task DeleteAsync(AccAIDbContext db)
    {
        RequireOffice(db);
        var officeId = db.OfficeId!.Value;
        if (!await db.Offices.AnyAsync(o => o.Id == officeId)) throw new ValidationFailedException(["Офисът не е намерен."]);
        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            foreach (var id in await db.Companies.Select(c => c.Id).ToListAsync())
                await CompanyTransfer.DeleteAsync(db, id);
            // Bulk deletes: no audit rows are written, so nothing points at the office afterwards.
            await db.AuditLog.Where(a => a.OfficeId == officeId).ExecuteDeleteAsync();
            await db.Users.Where(u => u.OfficeId == officeId).ExecuteDeleteAsync();
            await db.Offices.Where(o => o.Id == officeId).ExecuteDeleteAsync();
            await tx.CommitAsync();
        });
    }

    private static string Safe(string s)
    {
        var bad = Path.GetInvalidFileNameChars().Concat(['/', '\\', ':', '*', '?', '"', '<', '>', '|']).ToHashSet();
        var clean = new string(s.Select(ch => bad.Contains(ch) ? '_' : ch).ToArray()).Trim();
        return clean.Length == 0 ? "company" : clean;
    }
}
