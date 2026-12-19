using AccAI.Core.Entities;
using AccAI.Data;
using AccAI.Data.Backup;
using AccAI.Data.Services;
using Microsoft.Data.Sqlite;

namespace AccAI.Tests;

public sealed class BackupTests : IDisposable
{
    private static readonly DateOnly Day = new(2026, 3, 10);
    private readonly string _dir = Directory.CreateTempSubdirectory("accai-backup-").FullName;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private string PathOf(string name) => Path.Combine(_dir, name);

    private static AccAIDbContext Open(string path) => new(Database.SqliteOptions(path));

    private static async Task<int> AddCompanyAsync(AccAIDbContext db, string name, string eik, bool withData)
    {
        var company = await new CompanyService(db).CreateAsync(new Company { Name = name, Eik = eik, IsVatRegistered = true, VatNumber = "BG" + eik, ActivityCode = Nomenclatures.PayrollFixtures.Activity }, 2026);
        if (!withData) return company.Id;

        var ledger = new LedgerService(db);
        var accounts = new AccountService(db);
        var contact = await new ContactService(db).SaveAsync(new Contact { CompanyId = company.Id, Name = "Клиент АД", Eik = "831641791", IsCustomer = true, IsSupplier = true });
        var documents = new DocumentService(db, ledger);
        var sale = new Document
        {
            CompanyId = company.Id, Direction = DocumentDirection.Sale, Type = DocumentType.Invoice, IssueDate = Day, TaxEventDate = Day, ContactId = contact.Id,
            Lines = { new DocumentLine { Description = "Услуга", Quantity = 2, UnitPrice = 50m, VatRate = 20, AccountId = (await accounts.GetByCodeAsync(company.Id, "703")).Id } },
        };
        await documents.SaveDraftAsync(sale);
        await documents.PostAsync(sale.Id);

        var payments = new PaymentService(db, ledger);
        var p = await payments.SaveDraftAsync(new Payment
        {
            CompanyId = company.Id, Direction = PaymentDirection.Receipt, Date = Day.AddDays(3),
            MoneyAccountId = (await accounts.GetByCodeAsync(company.Id, "503")).Id, CounterAccountId = (await accounts.GetByCodeAsync(company.Id, "411")).Id,
            ContactId = contact.Id, Amount = 50m, Allocations = { new PaymentAllocation { DocumentId = sale.Id, Amount = 50m } },
        });
        await payments.PostAsync(p.Id);

        var payroll = new PayrollService(db, ledger);
        await payroll.SaveEmployeeAsync(new Employee
        {
            CompanyId = company.Id, FirstName = "Иван", MiddleName = "Петров", LastName = "Иванов", Egn = "7501020018", Position = "Счетоводител",
            StartDate = new DateOnly(2025, 1, 1), BaseSalary = 2000m,
            NkpdCode = Nomenclatures.PayrollFixtures.Accountant,
        });
        var run = await payroll.CalculateAsync(company.Id, 2026, 3);
        await payroll.PostAsync(run.Id);
        await TestDb.AddTaxDifferencesAsync(db, company.Id);
        return company.Id;
    }

    private static Dictionary<string, long> Counts(string path)
    {
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        c.Open();
        var tables = new List<string>();
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' AND name NOT LIKE '__EF%' AND name <> 'Users'";
            using var r = cmd.ExecuteReader();
            while (r.Read()) tables.Add(r.GetString(0));
        }
        return tables.ToDictionary(t => t, t =>
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"SELECT COUNT(*) FROM \"{t}\"";
            return (long)cmd.ExecuteScalar()!;
        });
    }

    /// <summary>Debit and credit per account code for a company, as text, to compare books across databases.</summary>
    private static string Books(string path, int companyId)
    {
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT a.Code, e.Number, l.Debit, l.Credit, IFNULL(ct.Eik, '') FROM JournalLines l
            JOIN JournalEntries e ON e.Id = l.JournalEntryId JOIN Accounts a ON a.Id = l.AccountId LEFT JOIN Contacts ct ON ct.Id = l.ContactId
            WHERE e.CompanyId = $id ORDER BY e.Number, a.Code, l.Debit, l.Credit
            """;
        cmd.Parameters.AddWithValue("$id", companyId);
        using var r = cmd.ExecuteReader();
        var lines = new List<string>();
        while (r.Read()) lines.Add($"{r.GetValue(0)}|{r.GetValue(1)}|{r.GetValue(2)}|{r.GetValue(3)}|{r.GetValue(4)}");
        return string.Join("\n", lines);
    }

    /// <summary>Each reversal with the description and year of the difference it reverses, to check links survive new ids.</summary>
    private static string TaxDifferenceLinks(string path, int companyId)
    {
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT d.Description, d.OriginYear, d.Amount, r.Year, r.Amount FROM TaxDifferenceReversals r
            JOIN TaxDifferences d ON d.Id = r.TaxDifferenceId
            WHERE r.CompanyId = $id AND d.CompanyId = $id ORDER BY d.Description, r.Year
            """;
        cmd.Parameters.AddWithValue("$id", companyId);
        using var r = cmd.ExecuteReader();
        var lines = new List<string>();
        while (r.Read()) lines.Add($"{r.GetValue(0)}|{r.GetValue(1)}|{r.GetValue(2)}|{r.GetValue(3)}|{r.GetValue(4)}");
        Assert.NotEmpty(lines);
        return string.Join("\n", lines);
    }

    [Fact]
    public async Task CompanyExportAndImport()
    {
        var main = PathOf("main.db");
        int a, b;
        await using (var db = Open(main))
        {
            Database.Migrate(db);
            await new UserService(db).CreateAsync("admin", "Админ", "password1", UserRole.Admin);
            a = await AddCompanyAsync(db, "Алфа ЕООД", "121684727", withData: true);
            b = await AddCompanyAsync(db, "Бета ООД", "200000002", withData: false);
        }

        var file = PathOf("alfa.accai");
        DataTransfer.ExportCompany(main, a, file);
        Assert.Equal(new DataTransfer.CompanyFileInfo("Алфа ЕООД", "121684727"), DataTransfer.ReadCompanyFile(file));
        var exported = Counts(file);
        Assert.Equal(1, exported["Companies"]);
        foreach (var t in new[] { "Documents", "DocumentLines", "JournalEntries", "JournalLines", "Payments", "PaymentAllocations", "Employees", "PayrollRuns", "Payslips", "AuditLog", "TaxDifferences", "TaxDifferenceReversals" })
            Assert.True(exported[t] > 0, t);

        // The other company's file holds none of Alfa's documents.
        var betaFile = PathOf("beta.accai");
        DataTransfer.ExportCompany(main, b, betaFile);
        Assert.Equal(0, Counts(betaFile)["Documents"]);

        // Import into another installation: every table arrives, with the same books.
        var other = PathOf("other.db");
        await using (var db = Open(other)) Database.Migrate(db);
        var imported = DataTransfer.ImportCompany(other, file);
        Assert.Equal(exported, Counts(other));
        Assert.Equal(Books(main, a), Books(other, imported));
        Assert.Equal(TaxDifferenceLinks(main, a), TaxDifferenceLinks(other, imported));

        // Importing the same company again needs the replace option.
        var dup = Assert.Throws<ValidationFailedException>(() => DataTransfer.ImportCompany(other, file));
        Assert.Contains(dup.Errors, m => m.Contains("121684727"));
        Assert.Equal(imported, DataTransfer.FindCompany(other, "121684727"));
        var replaced = DataTransfer.ImportCompany(other, file, replaceCompanyId: imported);
        Assert.Equal(exported, Counts(other));
        Assert.Equal(Books(main, a), Books(other, replaced));

        // Next to another company, the imported one gets new ids and the existing one is untouched.
        var before = Books(main, a);
        DataTransfer.ImportCompany(main, betaFile, replaceCompanyId: b);
        Assert.Equal(before, Books(main, a));
        Assert.Equal(2, Counts(main)["Companies"]);
    }

    [Fact]
    public async Task FullBackupAndRestore()
    {
        var main = PathOf("main.db");
        await using (var db = Open(main))
        {
            Database.Migrate(db);
            await new UserService(db).CreateAsync("admin", "Админ", "password1", UserRole.Admin);
            await AddCompanyAsync(db, "Алфа ЕООД", "121684727", withData: true);
        }
        var backup = PathOf("full.db");
        DataTransfer.BackupAll(main, backup);
        var counts = Counts(main);

        await using (var db = Open(main)) await AddCompanyAsync(db, "Бета ООД", "200000002", withData: false);
        Assert.Equal(2, Counts(main)["Companies"]);

        var safety = DataTransfer.RestoreAll(backup, main);
        Assert.Equal(counts, Counts(main));
        Assert.True(File.Exists(safety));
        Assert.Equal(2, Counts(safety)["Companies"]);
        await using (var db = Open(main)) Assert.NotNull(await new UserService(db).AuthenticateAsync("admin", "password1"));

        // A single-company file is not a full backup.
        var file = PathOf("alfa.accai");
        DataTransfer.ExportCompany(main, 1, file);
        Assert.Throws<ValidationFailedException>(() => DataTransfer.RestoreAll(file, main));
        File.WriteAllText(PathOf("junk.db"), "not a database");
        Assert.Throws<ValidationFailedException>(() => DataTransfer.ImportCompany(main, PathOf("junk.db")));
    }

    [Fact]
    public async Task DeleteCompanyAndClearAll()
    {
        var main = PathOf("main.db");
        int a, b;
        await using (var db = Open(main))
        {
            Database.Migrate(db);
            await new UserService(db).CreateAsync("admin", "Админ", "password1", UserRole.Admin);
            a = await AddCompanyAsync(db, "Алфа ЕООД", "121684727", withData: true);
            b = await AddCompanyAsync(db, "Бета ООД", "200000002", withData: true);
        }
        var booksB = Books(main, b);
        var full = Counts(main);

        var saved = DataTransfer.DeleteCompany(main, a);
        Assert.Null(DataTransfer.FindCompany(main, "121684727"));
        Assert.Equal(booksB, Books(main, b));
        var afterDelete = Counts(main);
        Assert.Equal(1, afterDelete["Companies"]);
        Assert.Equal(full["Documents"] / 2, afterDelete["Documents"]);
        Assert.Equal(full["JournalLines"] / 2, afterDelete["JournalLines"]);

        // The deleted company comes back from its safety file.
        DataTransfer.ImportCompany(main, saved);
        Assert.Equal(full["JournalLines"], Counts(main)["JournalLines"]);

        var backup = DataTransfer.ClearAll(main);
        var empty = Counts(main);
        // Company data is gone; the server's regulatory data (rule history, approved nomenclature versions, the journal) stays.
        Assert.All(empty.Where(kv => !DataTransfer.RegulatoryTables.Contains(kv.Key)), kv => Assert.True(kv.Value == 0, kv.Key));
        await using (var db = Open(main)) Assert.NotNull(await new UserService(db).AuthenticateAsync("admin", "password1"));
        Assert.Equal(2, Counts(backup)["Companies"]);

        // A different archive can be loaded into the empty program.
        DataTransfer.ImportCompany(main, saved);
        Assert.Equal(1, Counts(main)["Companies"]);
    }

    [Fact]
    public async Task DefaultAdminAndPasswordReset()
    {
        await using var t = await TestDb.CreateAsync();
        var users = new UserService(t.Db);
        await users.EnsureDefaultAdminAsync();
        await users.EnsureDefaultAdminAsync();
        var admin = Assert.Single(await users.ListAsync());
        Assert.Equal(UserRole.Admin, admin.Role);
        var signedIn = await users.AuthenticateAsync("marinmanev", "12435678");
        Assert.NotNull(signedIn);
        Assert.False(signedIn!.MustChangePassword);

        var clerk = await users.CreateAsync("maria", "Мария", "password2", UserRole.Accountant);
        await users.ChangePasswordAsync(clerk.Id, "temporary1", mustChange: true);
        Assert.True((await users.AuthenticateAsync("maria", "temporary1"))!.MustChangePassword);
        await Assert.ThrowsAsync<ValidationFailedException>(() => users.ChangePasswordAsync(clerk.Id, "temporary1"));
        await users.ChangePasswordAsync(clerk.Id, "mynewpass1");
        Assert.False((await users.AuthenticateAsync("maria", "mynewpass1"))!.MustChangePassword);
    }

    [Fact]
    public async Task LastAdminStays()
    {
        await using var t = await TestDb.CreateAsync();
        var users = new UserService(t.Db);
        var admin = await users.CreateAsync("admin", "Админ", "password1", UserRole.Admin);
        var clerk = await users.CreateAsync("maria", "Мария", "password2", UserRole.Accountant);
        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => users.UpdateAsync(admin.Id, "Админ", UserRole.Viewer, true));
        Assert.Contains(ex.Errors, m => m.Contains("администратор"));
        await users.UpdateAsync(clerk.Id, "Мария Иванова", UserRole.Admin, true);
        await users.UpdateAsync(admin.Id, "Админ", UserRole.Viewer, false);
        Assert.Null(await users.AuthenticateAsync("admin", "password1"));
        Assert.NotNull(await users.AuthenticateAsync("maria", "password2"));
        Assert.Equal(2, (await users.ListAsync()).Count);
    }
}
