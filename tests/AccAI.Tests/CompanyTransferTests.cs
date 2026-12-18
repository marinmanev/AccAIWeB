using AccAI.Core.Entities;
using AccAI.Data;
using AccAI.Data.Backup;
using AccAI.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Tests;

/// <summary>Company files move between the desktop format and any database, office walls included.</summary>
public class CompanyTransferTests
{
    private sealed record OfficeUser(string UserName, int? OfficeId) : ICurrentUser;

    private static async Task<(TestDb T, Office A, Office B)> TwoOfficesAsync()
    {
        var t = TestDb.CreateEmpty();
        var offices = new OfficeService(t.Db);
        var (a, _) = await offices.SignUpAsync("Офис А", "ana@example.com", "Ана", "parola123");
        var (b, _) = await offices.SignUpAsync("Офис Б", "boris@example.com", "Борис", "parola456");
        return (t, a, b);
    }

    /// <summary>A company with a posted invoice, a payment against it and a sub-account.</summary>
    private static async Task<Company> BusyCompanyAsync(AccAIDbContext db)
    {
        var company = await new CompanyService(db).CreateAsync(new Company { Name = "Алфа ООД", Eik = "121684727", IsVatRegistered = true, VatNumber = "BG121684727" }, 2026);
        var accounts = new AccountService(db);
        var bank = await accounts.GetByCodeAsync(company.Id, "503");
        var dsk = await accounts.AddSubAccountAsync(bank.Id, "503.1", "Банка ДСК");
        var contact = await new ContactService(db).SaveAsync(new Contact { CompanyId = company.Id, Name = "Клиент АД", Eik = "831641791", IsCustomer = true });
        var ledger = new LedgerService(db);
        var docs = new DocumentService(db, ledger);
        var revenue = await accounts.GetByCodeAsync(company.Id, "703");
        var doc = await docs.SaveDraftAsync(new Document
        {
            CompanyId = company.Id, Direction = DocumentDirection.Sale, ContactId = contact.Id,
            IssueDate = new DateOnly(2026, 3, 2), TaxEventDate = new DateOnly(2026, 3, 2), Currency = "EUR",
            Lines = [new DocumentLine { Description = "Услуга", Quantity = 1, UnitPrice = 100, VatRate = 20, AccountId = revenue.Id }],
        });
        await docs.PostAsync(doc.Id);
        var payments = new PaymentService(db, ledger);
        var customers = await accounts.GetByCodeAsync(company.Id, "411");
        var p = await payments.SaveDraftAsync(new Payment
        {
            CompanyId = company.Id, Direction = PaymentDirection.Receipt, Date = new DateOnly(2026, 3, 10), ContactId = contact.Id,
            MoneyAccountId = dsk.Id, CounterAccountId = customers.Id, Amount = 120, Description = "Плащане",
            Allocations = [new PaymentAllocation { DocumentId = doc.Id, Amount = 120 }],
        });
        await payments.PostAsync(p.Id);
        // A stock purchase, so the file has stock movements (their ids are long, not int).
        var item = await new InventoryService(db).SaveItemAsync(new Item { CompanyId = company.Id, Code = "A1", Name = "Тонер", Kind = ItemKind.Goods });
        var goods = await accounts.GetByCodeAsync(company.Id, "304");
        var purchase = await docs.SaveDraftAsync(new Document
        {
            CompanyId = company.Id, Direction = DocumentDirection.Purchase, Type = DocumentType.Invoice, Number = "0000000001", ContactId = contact.Id,
            IssueDate = new DateOnly(2026, 3, 5), TaxEventDate = new DateOnly(2026, 3, 5),
            Lines = [new DocumentLine { ItemId = item.Id, Description = item.Name, Quantity = 4, UnitPrice = 10, VatRate = 20, AccountId = goods.Id }],
        });
        await docs.PostAsync(purchase.Id);
        await TestDb.AddTaxDifferencesAsync(db, company.Id);
        return company;
    }

    private static async Task<object[]> SnapshotAsync(AccAIDbContext db, int companyId) =>
    [
        await db.Accounts.CountAsync(a => a.CompanyId == companyId),
        await db.Accounts.CountAsync(a => a.CompanyId == companyId && a.ParentId != null),
        await db.Documents.CountAsync(d => d.CompanyId == companyId && d.Status == DocumentStatus.Posted),
        await db.JournalEntries.CountAsync(e => e.CompanyId == companyId),
        await db.JournalLines.CountAsync(l => db.JournalEntries.Any(e => e.Id == l.JournalEntryId && e.CompanyId == companyId)),
        await db.PaymentAllocations.CountAsync(),
        await db.TaxDifferences.CountAsync(d => d.CompanyId == companyId),
        // Every reversal still points at a difference of the same company with the same amount and year.
        string.Join(";", (await (from r in db.TaxDifferenceReversals
                                 join d in db.TaxDifferences on r.TaxDifferenceId equals d.Id
                                 where r.CompanyId == companyId && d.CompanyId == companyId
                                 orderby d.OriginYear, r.Year
                                 select new { d.OriginYear, Origin = d.Amount, r.Year, r.Amount }).ToListAsync())
            .Select(x => $"{x.OriginYear}/{x.Origin:0.##}->{x.Year}/{x.Amount:0.##}")),
        (await new LedgerService(db).TrialBalanceAsync(companyId, new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31)))
            .Sum(r => r.ClosingDebit),
    ];

    [Fact]
    public async Task A_company_round_trips_through_a_file_into_another_office()
    {
        var (t, a, b) = await TwoOfficesAsync();
        await using var _t = t;
        await using var dbA = t.NewContext(new OfficeUser("ana@example.com", a.Id));
        var company = await BusyCompanyAsync(dbA);
        var before = await SnapshotAsync(dbA, company.Id);

        var file = await CompanyTransfer.ExportAsync(t.NewContext(new OfficeUser("ana@example.com", a.Id)), company.Id);
        Assert.Equal("121684727", CompanyTransfer.ReadInfo(file).Eik);

        await using var dbB = t.NewContext(new OfficeUser("boris@example.com", b.Id));
        var newId = await CompanyTransfer.ImportAsync(dbB, file);
        await using var readB = t.NewContext(new OfficeUser("boris@example.com", b.Id));
        Assert.Equal(b.Id, (await readB.Companies.SingleAsync(c => c.Id == newId)).OfficeId);
        var after = await SnapshotAsync(readB, newId);
        Assert.Equal(before[..4], after[..4]);
        Assert.Equal(before[6..], after[6..]);
        Assert.Equal(2, after[6]);
        Assert.Equal("2025/1200->2026/700", (string)after[7]);
        Assert.True(await readB.AuditLog.AnyAsync(x => x.CompanyId == newId));

        // Importing the same ЕИК again is refused unless it replaces the existing company.
        await using var again = t.NewContext(new OfficeUser("boris@example.com", b.Id));
        await Assert.ThrowsAsync<ValidationFailedException>(() => CompanyTransfer.ImportAsync(again, file));
        await using var replace = t.NewContext(new OfficeUser("boris@example.com", b.Id));
        // Replacing deletes the existing company, so it needs a complete archive of it first.
        var noArchive = await Assert.ThrowsAsync<ValidationFailedException>(() => CompanyTransfer.ImportAsync(replace, file, newId));
        Assert.Contains("няма архив", noArchive.Errors[0]);
        var current = await CompanyTransfer.ExportAsync(replace, newId);
        var replacedId = await CompanyTransfer.ImportAsync(replace, file, newId, current);
        await using var check = t.NewContext(new OfficeUser("boris@example.com", b.Id));
        Assert.Equal(1, await check.Companies.CountAsync());
        Assert.Equal(before[3], await check.JournalEntries.CountAsync(e => e.CompanyId == replacedId));

        // Office A's company is untouched.
        await using var readA = t.NewContext(new OfficeUser("ana@example.com", a.Id));
        Assert.Equal(before[..4], (await SnapshotAsync(readA, company.Id))[..4]);
    }

    [Fact]
    public async Task The_desktop_file_format_reads_back_with_the_desktop_code()
    {
        var (t, a, _) = await TwoOfficesAsync();
        await using var _t = t;
        await using var dbA = t.NewContext(new OfficeUser("ana@example.com", a.Id));
        var company = await BusyCompanyAsync(dbA);
        var file = await CompanyTransfer.ExportAsync(dbA, company.Id);

        // The desktop program imports with DataTransfer into its SQLite database.
        var dir = Directory.CreateTempSubdirectory("accai-desktop");
        try
        {
            var dbPath = Path.Combine(dir.FullName, "accai.db");
            using (var desktop = new AccAIDbContext(AccAI.Data.Database.SqliteOptions(dbPath))) AccAI.Data.Database.Migrate(desktop);
            var filePath = Path.Combine(dir.FullName, "company.accai");
            await File.WriteAllBytesAsync(filePath, file);
            var id = DataTransfer.ImportCompany(dbPath, filePath);
            await using var desktopDb = new AccAIDbContext(AccAI.Data.Database.SqliteOptions(dbPath));
            Assert.Equal("Алфа ООД", (await desktopDb.Companies.SingleAsync(c => c.Id == id)).Name);
            Assert.Equal(await dbA.JournalEntries.CountAsync(e => e.CompanyId == company.Id), await desktopDb.JournalEntries.CountAsync(e => e.CompanyId == id));
            Assert.Equal(2, await desktopDb.TaxDifferences.CountAsync(d => d.CompanyId == id));
            var reversal = await desktopDb.TaxDifferenceReversals.SingleAsync(r => r.CompanyId == id);
            Assert.Equal(1200m, (await desktopDb.TaxDifferences.SingleAsync(d => d.Id == reversal.TaxDifferenceId)).Amount);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Deleting_a_company_removes_all_its_rows_and_nothing_else()
    {
        var (t, a, b) = await TwoOfficesAsync();
        await using var _t = t;
        await using var dbA = t.NewContext(new OfficeUser("ana@example.com", a.Id));
        var companyA = await BusyCompanyAsync(dbA);
        await using var dbB = t.NewContext(new OfficeUser("boris@example.com", b.Id));
        var companyB = await BusyCompanyAsync(dbB);

        await using var del = t.NewContext(new OfficeUser("ana@example.com", a.Id));
        await CompanyTransfer.DeleteAsync(del, companyA.Id);
        // Office A can't delete office B's company.
        await Assert.ThrowsAsync<ValidationFailedException>(() => CompanyTransfer.DeleteAsync(del, companyB.Id));

        await using var all = t.NewContext();
        Assert.False(await all.Companies.AnyAsync(c => c.Id == companyA.Id));
        Assert.False(await all.JournalEntries.AnyAsync(e => e.CompanyId == companyA.Id));
        Assert.False(await all.Accounts.AnyAsync(x => x.CompanyId == companyA.Id));
        Assert.False(await all.TaxDifferences.AnyAsync(x => x.CompanyId == companyA.Id));
        Assert.False(await all.TaxDifferenceReversals.AnyAsync(x => x.CompanyId == companyA.Id));
        Assert.Equal(2, await all.TaxDifferences.CountAsync(x => x.CompanyId == companyB.Id));
        Assert.Equal(1, await all.TaxDifferenceReversals.CountAsync(x => x.CompanyId == companyB.Id));
        Assert.True(await all.JournalEntries.AnyAsync(e => e.CompanyId == companyB.Id));
        Assert.Equal(1, await all.PaymentAllocations.CountAsync());
    }

    [Fact]
    public async Task Office_export_has_every_company_and_no_passwords()
    {
        var (t, a, b) = await TwoOfficesAsync();
        await using var _t = t;
        await using var dbA = t.NewContext(new OfficeUser("ana@example.com", a.Id));
        await BusyCompanyAsync(dbA);
        await new CompanyService(dbA).CreateAsync(new Company { Name = "Бета ЕООД", Eik = "175074752" }, 2026);
        await using var dbB = t.NewContext(new OfficeUser("boris@example.com", b.Id));
        await new CompanyService(dbB).CreateAsync(new Company { Name = "Чужда ЕООД", Eik = "130460283" }, 2026);

        var zip = await OfficeTransfer.ExportAsync(t.NewContext(new OfficeUser("ana@example.com", a.Id)));
        using var archive = new System.IO.Compression.ZipArchive(new MemoryStream(zip));
        var names = archive.Entries.Select(e => e.FullName).OrderBy(n => n).ToList();
        Assert.Equal(["companies/Алфа ООД 121684727.accai", "companies/Бета ЕООД 175074752.accai", "manifest.json", "office.json"], names);
        using var reader = new StreamReader(archive.GetEntry("office.json")!.Open());
        var json = await reader.ReadToEndAsync();
        Assert.Contains("ana@example.com", json);
        Assert.DoesNotContain("boris", json);
        Assert.DoesNotContain("Чужда", json);
        Assert.DoesNotContain("PasswordHash", json);

        // Each company file in the office archive imports back with its tax difference register.
        using var entry = new MemoryStream();
        await using (var s = archive.GetEntry("companies/Алфа ООД 121684727.accai")!.Open()) await s.CopyToAsync(entry);
        await using var importB = t.NewContext(new OfficeUser("boris@example.com", b.Id));
        var imported = await CompanyTransfer.ImportAsync(importB, entry.ToArray());
        await using var readB = t.NewContext(new OfficeUser("boris@example.com", b.Id));
        Assert.Equal(2, await readB.TaxDifferences.CountAsync(d => d.CompanyId == imported));
        Assert.Equal(700m, (await readB.TaxDifferenceReversals.SingleAsync(r => r.CompanyId == imported)).Amount);
    }

    [Fact]
    public async Task Deleting_an_office_removes_only_its_data()
    {
        var (t, a, b) = await TwoOfficesAsync();
        await using var _t = t;
        await using (var dbA = t.NewContext(new OfficeUser("ana@example.com", a.Id))) await BusyCompanyAsync(dbA);
        int bCompany;
        await using (var dbB = t.NewContext(new OfficeUser("boris@example.com", b.Id)))
            bCompany = (await BusyCompanyAsync(dbB)).Id;

        var archiveA = await OfficeTransfer.ExportAsync(t.NewContext(new OfficeUser("ana@example.com", a.Id)));
        await OfficeTransfer.DeleteAsync(t.NewContext(new OfficeUser("ana@example.com", a.Id)), archiveA);

        await using var all = t.NewContext(null);
        Assert.False(await all.Offices.AnyAsync(o => o.Id == a.Id));
        Assert.False(await all.Users.AnyAsync(u => u.OfficeId == a.Id));
        Assert.False(await all.AuditLog.AnyAsync(x => x.OfficeId == a.Id));
        Assert.Equal([bCompany], await all.Companies.Select(c => c.Id).ToListAsync());
        Assert.True(await all.JournalEntries.AnyAsync(e => e.CompanyId == bCompany));
        Assert.Equal(await all.JournalEntries.CountAsync(), await all.JournalEntries.CountAsync(e => e.CompanyId == bCompany));
        Assert.Equal(await all.TaxDifferences.CountAsync(), await all.TaxDifferences.CountAsync(e => e.CompanyId == bCompany));
        Assert.Equal(1, await all.TaxDifferenceReversals.CountAsync());
        Assert.NotNull(await new OfficeService(t.NewContext(null)).AuthenticateAsync("boris@example.com", "parola456"));
    }
}
