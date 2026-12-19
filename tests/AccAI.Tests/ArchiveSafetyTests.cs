using System.IO.Compression;
using AccAI.Core.Archiving;
using AccAI.Core.Entities;
using AccAI.Data;
using AccAI.Data.Backup;
using AccAI.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Tests;

/// <summary>
/// Phase 6: nothing is deleted from the server unless a complete, intact archive of exactly the data being
/// deleted has been verified; archives report their contents and retention dates and can be restored.
/// </summary>
public class ArchiveSafetyTests
{
    private sealed record OfficeUser(string UserName, int? OfficeId) : ICurrentUser;

    private static async Task<(TestDb T, Office Office, Company Company)> OfficeWithCompanyAsync()
    {
        var t = TestDb.CreateEmpty();
        var (office, _) = await new OfficeService(t.Db).SignUpAsync("Офис А", "ana@example.com", "Ана", "parola123");
        await using var db = t.NewContext(new OfficeUser("ana@example.com", office.Id));
        var company = await new CompanyService(db).CreateAsync(new Company { Name = "Алфа ООД", Eik = "121684727" }, 2026);
        await new CompanyService(db).CreateAsync(new Company { Name = "Бета ЕООД", Eik = "175074752" }, 2026);
        await new ContactService(db).SaveAsync(new Contact { CompanyId = company.Id, Name = "Клиент АД", Eik = "831641791", IsCustomer = true });
        await TestDb.AddTaxDifferencesAsync(db, company.Id);
        var ledger = new LedgerService(db);
        var accounts = new AccountService(db);
        var entry = new JournalEntry
        {
            CompanyId = company.Id, Date = new DateOnly(2026, 4, 1), Description = "Начално салдо",
            Lines =
            [
                new JournalLine { AccountId = (await accounts.GetByCodeAsync(company.Id, "503")).Id, Debit = 100m },
                new JournalLine { AccountId = (await accounts.GetByCodeAsync(company.Id, "101")).Id, Credit = 100m },
            ],
        };
        await ledger.PostAsync(entry);
        return (t, office, company);
    }

    private static AccAIDbContext Ctx(TestDb t, Office o) => t.NewContext(new OfficeUser("ana@example.com", o.Id));

    private static byte[] Rewrite(byte[] zip, Func<string, byte[], byte[]?> change)
    {
        var entries = new List<(string, byte[])>();
        using (var a = new ZipArchive(new MemoryStream(zip)))
            foreach (var e in a.Entries)
            {
                using var ms = new MemoryStream();
                using (var s = e.Open()) s.CopyTo(ms);
                if (change(e.FullName, ms.ToArray()) is { } bytes) entries.Add((e.FullName, bytes));
            }
        using var outMs = new MemoryStream();
        using (var a = new ZipArchive(outMs, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, bytes) in entries)
            {
                using var w = a.CreateEntry(name).Open();
                w.Write(bytes);
            }
        return outMs.ToArray();
    }

    private static async Task AssertOfficeIntactAsync(TestDb t, Office o)
    {
        await using var all = t.NewContext();
        Assert.True(await all.Offices.AnyAsync(x => x.Id == o.Id));
        Assert.Equal(2, await all.Companies.CountAsync(c => c.OfficeId == o.Id));
    }

    [Fact]
    public async Task An_office_is_not_closed_without_an_archive_or_with_a_broken_one()
    {
        var (t, o, _) = await OfficeWithCompanyAsync();
        await using var _t = t;
        var zip = await OfficeTransfer.ExportAsync(Ctx(t, o));

        await Assert.ThrowsAsync<ValidationFailedException>(() => OfficeTransfer.DeleteAsync(Ctx(t, o), null));
        // Truncated download.
        var truncated = zip[..(zip.Length / 2)];
        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => OfficeTransfer.DeleteAsync(Ctx(t, o), truncated));
        Assert.Contains(ex.Errors, e => e.Contains("ZIP"));
        // A company file changed after export: the manifest hash no longer matches.
        var tampered = Rewrite(zip, (n, b) => n.EndsWith(".accai") && n.Contains("Алфа") ? b.Concat(new byte[] { 0 }).ToArray() : b);
        ex = await Assert.ThrowsAsync<ValidationFailedException>(() => OfficeTransfer.DeleteAsync(Ctx(t, o), tampered));
        Assert.Contains(ex.Errors, e => e.Contains("Контролната сума"));
        // A company file removed together with its manifest line is still caught: the company is missing.
        var missing = Rewrite(zip, (n, b) => n.Contains("Бета") ? null : b);
        ex = await Assert.ThrowsAsync<ValidationFailedException>(() => OfficeTransfer.DeleteAsync(Ctx(t, o), missing));
        Assert.Contains(ex.Errors, e => e.Contains("Бета"));
        // No manifest at all (an archive from before this check).
        var noManifest = Rewrite(zip, (n, b) => n == OfficeTransfer.ManifestEntry ? null : b);
        ex = await Assert.ThrowsAsync<ValidationFailedException>(() => OfficeTransfer.DeleteAsync(Ctx(t, o), noManifest));
        Assert.Contains(ex.Errors, e => e.Contains("manifest.json"));

        await AssertOfficeIntactAsync(t, o);
    }

    [Fact]
    public async Task An_archive_made_before_a_change_does_not_allow_deleting_the_newer_data()
    {
        var (t, o, company) = await OfficeWithCompanyAsync();
        await using var _t = t;
        var zip = await OfficeTransfer.ExportAsync(Ctx(t, o));
        await using (var db = Ctx(t, o))
            await new ContactService(db).SaveAsync(new Contact { CompanyId = company.Id, Name = "Нов доставчик", Eik = "130460283", IsSupplier = true });

        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => OfficeTransfer.DeleteAsync(Ctx(t, o), zip));
        Assert.Contains(ex.Errors, e => e.Contains("Contacts"));
        await AssertOfficeIntactAsync(t, o);

        var fresh = await OfficeTransfer.ExportAsync(Ctx(t, o));
        var report = await OfficeTransfer.DeleteAsync(Ctx(t, o), fresh);
        Assert.True(report.IsValid);
        await using var all = t.NewContext();
        Assert.False(await all.Offices.AnyAsync(x => x.Id == o.Id));
        Assert.False(await all.Contacts.AnyAsync());
    }

    [Fact]
    public async Task The_archive_report_lists_contents_hash_and_retention_dates()
    {
        var (t, o, company) = await OfficeWithCompanyAsync();
        await using var _t = t;
        var zip = await OfficeTransfer.ExportAsync(Ctx(t, o));
        var report = await OfficeTransfer.VerifyAsync(Ctx(t, o), zip);

        Assert.True(report.IsValid, string.Join("; ", report.Errors));
        Assert.Equal(CompanyTransfer.Sha256(zip), report.Sha256);
        Assert.Equal(64, report.Sha256.Length);
        Assert.Equal(1, report.Users);
        var alpha = report.Companies.Single(c => c.Report.Eik == company.Eik).Report;
        Assert.Equal(1, alpha.Tables.Single(x => x.Table == "Contacts").Rows);
        Assert.Equal(2, alpha.Tables.Single(x => x.Table == "TaxDifferences").Rows);
        Assert.Equal(1, alpha.Tables.Single(x => x.Table == "JournalEntries").Rows);
        var registers = alpha.Retention.Single(r => r.Rule == RetentionRules.RegistersAndStatements);
        Assert.Equal(2026, registers.LastYear);
        Assert.Equal(new DateOnly(2036, 12, 31), registers.KeepUntil);
        var payroll = alpha.Retention.Single(r => r.Rule == RetentionRules.Payroll);
        Assert.Null(payroll.KeepUntil);
    }

    [Fact]
    public void Retention_periods_are_fifty_years_for_payroll_and_ten_for_registers()
    {
        Assert.Equal(50, RetentionRules.PayrollYears);
        Assert.Equal(10, RetentionRules.RegistersYears);
        var notes = RetentionRules.For(lastPayrollYear: 2026, lastAccountingYear: 2027);
        Assert.Equal(new DateOnly(2076, 12, 31), notes[0].KeepUntil);
        Assert.Equal(new DateOnly(2037, 12, 31), notes[1].KeepUntil);
        Assert.All(notes, n => Assert.Contains("ЗСч", n.Rule.Article));
        Assert.All(notes, n => Assert.NotNull(n.Rule.OpenQuestion));
    }

    [Fact]
    public async Task A_closed_office_is_restored_from_its_archive_into_a_new_office()
    {
        var (t, o, company) = await OfficeWithCompanyAsync();
        await using var _t = t;
        IReadOnlyList<TableCount> before;
        await using (var db = Ctx(t, o)) before = await CompanyTransfer.CountsAsync(db, company.Id);
        var zip = await OfficeTransfer.ExportAsync(Ctx(t, o));
        await OfficeTransfer.DeleteAsync(Ctx(t, o), zip);

        var (c, _) = await new OfficeService(t.NewContext()).SignUpAsync("Офис В", "vera@example.com", "Вера", "parola789");
        await using var dbC = t.NewContext(new OfficeUser("vera@example.com", c.Id));
        var ids = await OfficeTransfer.RestoreCompaniesAsync(dbC, zip);
        Assert.Equal(2, ids.Count);
        await using var readC = t.NewContext(new OfficeUser("vera@example.com", c.Id));
        var alpha = await readC.Companies.SingleAsync(x => x.Eik == company.Eik);
        var after = await CompanyTransfer.CountsAsync(readC, alpha.Id);
        Assert.Equal(before.Select(x => (x.Table, x.Rows)), after.Select(x => (x.Table, x.Rows)));

        // Restoring again is refused as a whole: both companies already exist.
        await using var again = t.NewContext(new OfficeUser("vera@example.com", c.Id));
        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => OfficeTransfer.RestoreCompaniesAsync(again, zip));
        Assert.Equal("Нищо не е възстановено.", ex.Errors[0]);
        Assert.Equal(2, await t.NewContext(new OfficeUser("vera@example.com", c.Id)).Companies.CountAsync());
    }

    [Fact]
    public async Task A_company_is_deleted_only_with_a_matching_archive_and_the_deletion_is_logged()
    {
        var (t, o, company) = await OfficeWithCompanyAsync();
        await using var _t = t;
        int beta;
        await using (var db = Ctx(t, o)) beta = (await db.Companies.SingleAsync(c => c.Eik == "175074752")).Id;

        await Assert.ThrowsAsync<ValidationFailedException>(() => CompanyTransfer.DeleteVerifiedAsync(Ctx(t, o), company.Id, null));
        // The archive of another company does not allow deleting this one.
        var betaFile = await CompanyTransfer.ExportAsync(Ctx(t, o), beta);
        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => CompanyTransfer.DeleteVerifiedAsync(Ctx(t, o), company.Id, betaFile));
        Assert.Contains(ex.Errors, e => e.Contains("175074752"));
        // A damaged file is refused.
        await Assert.ThrowsAsync<ValidationFailedException>(() => CompanyTransfer.DeleteVerifiedAsync(Ctx(t, o), company.Id, new byte[] { 1, 2, 3 }));

        var (file, report) = await CompanyTransfer.ExportVerifiedAsync(Ctx(t, o), company.Id);
        await CompanyTransfer.DeleteVerifiedAsync(Ctx(t, o), company.Id, file);

        await using var read = Ctx(t, o);
        Assert.False(await read.Companies.AnyAsync(c => c.Id == company.Id));
        Assert.True(await read.Companies.AnyAsync(c => c.Id == beta));
        var log = await read.AuditLog.SingleAsync(a => a.Action == "Deleted" && a.EntityType == "Company");
        Assert.Null(log.CompanyId);
        Assert.Equal(o.Id, log.OfficeId);
        Assert.Contains(report.Sha256, log.Changes);
        Assert.Contains("121684727", log.Changes);
    }
}
