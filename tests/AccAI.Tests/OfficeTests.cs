using AccAI.Core.Entities;
using AccAI.Data;
using AccAI.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Tests;

/// <summary>Each office on the web sees and changes only its own users, companies and books.</summary>
public class OfficeTests
{
    private sealed record OfficeUser(string UserName, int? OfficeId) : ICurrentUser;

    private static async Task<(TestDb T, Office A, Office B)> TwoOfficesAsync()
    {
        var t = TestDb.CreateEmpty();
        var offices = new OfficeService(t.Db);
        var (a, _) = await offices.SignUpAsync("Счетоводна къща А", "ana@example.com", "Ана Иванова", "parola123");
        var (b, _) = await offices.SignUpAsync("Счетоводна къща Б", "boris@example.com", "Борис Петров", "parola456");
        return (t, a, b);
    

    [Fact]
    public async Task Office_cannot_forge_or_reassign_audit_entries_for_another_office()
    {
        var (t, a, b) = await TwoOfficesAsync();
        await using var _t = t;

        await using var dbA = t.NewContext(new OfficeUser("ana@example.com", a.Id));
        var companyA = await AddCompanyAsync(dbA, "Алфа ООД", "121684727");

        await using var dbB = t.NewContext(new OfficeUser("boris@example.com", b.Id));
        var companyB = await AddCompanyAsync(dbB, "Бета ЕООД", "831641791");

        // Seed an existing row owned by office B through the unscoped administrative context.
        var foreignAudit = new AuditEntry
        {
            TimestampUtc = DateTime.UtcNow,
            OfficeId = b.Id,
            CompanyId = companyB.Id,
            UserName = "boris@example.com",
            EntityType = nameof(Company),
            EntityId = companyB.Id.ToString(),
            Action = "Added",
            Changes = "{}",
        };
        t.Db.AuditLog.Add(foreignAudit);
        await t.Db.SaveChangesAsync();

        // A tenant cannot add an audit row directly into another office's journal.
        await using var addForeign = t.NewContext(new OfficeUser("ana@example.com", a.Id));
        addForeign.AuditLog.Add(new AuditEntry
        {
            TimestampUtc = DateTime.UtcNow,
            OfficeId = b.Id,
            CompanyId = companyB.Id,
            UserName = "ana@example.com",
            EntityType = nameof(Company),
            EntityId = companyB.Id.ToString(),
            Action = "Added",
            Changes = "{}",
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => addForeign.SaveChangesAsync());

        // Spoofing OfficeId on a detached entity must not let an office overwrite a foreign row by primary key.
        await using var updateForeign = t.NewContext(new OfficeUser("ana@example.com", a.Id));
        updateForeign.AuditLog.Update(new AuditEntry
        {
            Id = foreignAudit.Id,
            TimestampUtc = DateTime.UtcNow,
            OfficeId = a.Id,
            CompanyId = companyA.Id,
            UserName = "ana@example.com",
            EntityType = nameof(Company),
            EntityId = companyA.Id.ToString(),
            Action = "Modified",
            Changes = "{}",
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => updateForeign.SaveChangesAsync());

        // A row assigned to the caller's office still cannot point at another office's company.
        await using var foreignCompany = t.NewContext(new OfficeUser("ana@example.com", a.Id));
        foreignCompany.AuditLog.Add(new AuditEntry
        {
            TimestampUtc = DateTime.UtcNow,
            OfficeId = a.Id,
            CompanyId = companyB.Id,
            UserName = "ana@example.com",
            EntityType = nameof(Company),
            EntityId = companyB.Id.ToString(),
            Action = "Added",
            Changes = "{}",
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => foreignCompany.SaveChangesAsync());

        // A normal office-scoped audit row without an explicit OfficeId is stamped automatically.
        await using var ownAuditDb = t.NewContext(new OfficeUser("ana@example.com", a.Id));
        var ownAudit = new AuditEntry
        {
            TimestampUtc = DateTime.UtcNow,
            CompanyId = companyA.Id,
            UserName = "ana@example.com",
            EntityType = nameof(Company),
            EntityId = companyA.Id.ToString(),
            Action = "Added",
            Changes = "{}",
        };
        ownAuditDb.AuditLog.Add(ownAudit);
        await ownAuditDb.SaveChangesAsync();
        Assert.Equal(a.Id, ownAudit.OfficeId);

        await using var check = t.NewContext();
        Assert.Equal("boris@example.com", (await check.AuditLog.SingleAsync(x => x.Id == foreignAudit.Id)).UserName);
        Assert.Equal(b.Id, (await check.AuditLog.SingleAsync(x => x.Id == foreignAudit.Id)).OfficeId);
    }
}

    private static async Task<Company> AddCompanyAsync(AccAIDbContext db, string name, string eik) =>
        await new CompanyService(db).CreateAsync(new Company { Name = name, Eik = eik }, 2026);

    [Fact]
    public async Task Sign_up_creates_an_office_with_an_admin_who_can_sign_in()
    {
        var (t, a, _) = await TwoOfficesAsync();
        await using var _t = t;
        var user = await new OfficeService(t.NewContext()).AuthenticateAsync("ANA@example.com ", "parola123");
        Assert.NotNull(user);
        Assert.Equal(a.Id, user!.OfficeId);
        Assert.Equal(UserRole.Admin, user.Role);
        Assert.Null(await new OfficeService(t.NewContext()).AuthenticateAsync("ana@example.com", "wrong-pass"));
    }

    [Fact]
    public async Task Sign_up_refuses_a_used_email_and_bad_input()
    {
        var (t, _, _) = await TwoOfficesAsync();
        await using var _t = t;
        var offices = new OfficeService(t.NewContext());
        var e = await Assert.ThrowsAsync<ValidationFailedException>(() => offices.SignUpAsync("Друга", "Ana@Example.com", "Ана", "parola789"));
        Assert.Contains("Вече има регистрация с този имейл.", e.Errors);
        e = await Assert.ThrowsAsync<ValidationFailedException>(() => offices.SignUpAsync("", "not-an-email", "", "short"));
        Assert.Equal(4, e.Errors.Count);
    }

    [Fact]
    public async Task A_disabled_office_cannot_sign_in()
    {
        var (t, a, _) = await TwoOfficesAsync();
        await using var _t = t;
        var office = await t.Db.Offices.SingleAsync(o => o.Id == a.Id);
        office.IsActive = false;
        await t.Db.SaveChangesAsync();
        Assert.Null(await new OfficeService(t.NewContext()).AuthenticateAsync("ana@example.com", "parola123"));
    }

    [Fact]
    public async Task Offices_see_only_their_own_companies_users_and_books()
    {
        var (t, a, b) = await TwoOfficesAsync();
        await using var _t = t;
        await using var dbA = t.NewContext(new OfficeUser("ana@example.com", a.Id));
        await using var dbB = t.NewContext(new OfficeUser("boris@example.com", b.Id));
        var companyA = await AddCompanyAsync(dbA, "Алфа ООД", "121684727");
        // The same ЕИК can be a client of two offices.
        var companyB = await AddCompanyAsync(dbB, "Алфа ООД при Б", "121684727");
        Assert.Equal(a.Id, companyA.OfficeId);
        Assert.Equal(b.Id, companyB.OfficeId);

        await using var readA = t.NewContext(new OfficeUser("ana@example.com", a.Id));
        Assert.Equal(new[] { companyA.Id }, await readA.Companies.Select(c => c.Id).ToListAsync());
        Assert.Equal(new[] { "ana@example.com" }, await readA.Users.Select(u => u.UserName).ToListAsync());
        Assert.Equal(new[] { a.Id }, await readA.Offices.Select(o => o.Id).ToListAsync());
        Assert.All(await readA.Accounts.ToListAsync(), x => Assert.Equal(companyA.Id, x.CompanyId));
        Assert.Empty(await readA.Accounts.Where(x => x.CompanyId == companyB.Id).ToListAsync());
        Assert.Empty(await readA.FiscalYears.Where(f => f.CompanyId == companyB.Id).ToListAsync());
        Assert.All(await readA.AuditLog.ToListAsync(), x => Assert.Equal(a.Id, x.OfficeId));

        // Without an office (sign-in, admin tools) everything is visible.
        await using var all = t.NewContext();
        Assert.Equal(2, await all.Companies.CountAsync());
    }

    [Fact]
    public async Task An_office_cannot_write_into_another_offices_company()
    {
        var (t, a, b) = await TwoOfficesAsync();
        await using var _t = t;
        await using var dbB = t.NewContext(new OfficeUser("boris@example.com", b.Id));
        var companyB = await AddCompanyAsync(dbB, "Бета ЕООД", "831641791");

        await using var dbA = t.NewContext(new OfficeUser("ana@example.com", a.Id));
        // A forged company id, e.g. sent from a browser.
        dbA.Contacts.Add(new Contact { CompanyId = companyB.Id, Name = "Чужд", Eik = "121684727" });
        await Assert.ThrowsAsync<InvalidOperationException>(() => dbA.SaveChangesAsync());

        await using var dbA2 = t.NewContext(new OfficeUser("ana@example.com", a.Id));
        dbA2.Companies.Add(new Company { OfficeId = b.Id, Name = "Подхвърлена", Eik = "175074752" });
        await Assert.ThrowsAsync<InvalidOperationException>(() => dbA2.SaveChangesAsync());

        await using var check = t.NewContext();
        Assert.False(await check.Contacts.AnyAsync(c => c.Name == "Чужд"));
    }

    [Fact]
    public async Task Office_admins_manage_only_their_own_users()
    {
        var (t, a, _) = await TwoOfficesAsync();
        await using var _t = t;
        await using var dbA = t.NewContext(new OfficeUser("ana@example.com", a.Id));
        var users = new UserService(dbA);
        var colleague = await users.CreateAsync("maria@example.com", "Мария", "parola000", UserRole.Accountant);
        Assert.Equal(a.Id, colleague.OfficeId);
        // A name taken in another office is still taken.
        await Assert.ThrowsAsync<ValidationFailedException>(() => users.CreateAsync("boris@example.com", "Борис", "parola000", UserRole.Viewer));
        Assert.Equal(2, (await users.ListAsync()).Count);
        // Ana is her office's only admin, even though the other office has one too.
        var ana = (await users.ListAsync()).Single(u => u.UserName == "ana@example.com");
        await Assert.ThrowsAsync<ValidationFailedException>(() => users.UpdateAsync(ana.Id, "Ана", UserRole.Accountant, true));
    }

    [Fact]
    public async Task An_office_cannot_post_to_another_offices_accounts_or_overwrite_its_rows()
    {
        var (t, a, b) = await TwoOfficesAsync();
        await using var _t = t;
        await using var dbB = t.NewContext(new OfficeUser("boris@example.com", b.Id));
        var companyB = await AddCompanyAsync(dbB, "Бета ЕООД", "831641791");
        var contactB = await new ContactService(dbB).SaveAsync(new Contact { CompanyId = companyB.Id, Name = "Клиент на Б", Eik = "121684727", IsCustomer = true });
        var cashB = await new AccountService(dbB).GetByCodeAsync(companyB.Id, "501");

        await using var dbA = t.NewContext(new OfficeUser("ana@example.com", a.Id));
        var companyA = await AddCompanyAsync(dbA, "Алфа ООД", "121684727");
        var accounts = new AccountService(dbA);
        var capital = await accounts.GetByCodeAsync(companyA.Id, "101");

        // A journal line pointing at the other office's cash account.
        await using var post = t.NewContext(new OfficeUser("ana@example.com", a.Id));
        var entry = new JournalEntry
        {
            CompanyId = companyA.Id, Date = new DateOnly(2026, 3, 1), Description = "Подхвърлена сметка",
            Lines = [new JournalLine { AccountId = cashB.Id, Debit = 100 }, new JournalLine { AccountId = capital.Id, Credit = 100 }],
        };
        await Assert.ThrowsAnyAsync<Exception>(() => new LedgerService(post).PostAsync(entry));

        // Overwriting the other office's contact by its id, through an untracked update.
        await using var upd = t.NewContext(new OfficeUser("ana@example.com", a.Id));
        upd.Contacts.Update(new Contact { Id = contactB.Id, CompanyId = companyA.Id, Name = "Пренаписан", Eik = "121684727" });
        await Assert.ThrowsAnyAsync<Exception>(() => upd.SaveChangesAsync());

        await using var check = t.NewContext();
        Assert.Equal("Клиент на Б", (await check.Contacts.SingleAsync(c => c.Id == contactB.Id)).Name);
        Assert.False(await check.JournalEntries.AnyAsync(e => e.Description == "Подхвърлена сметка"));
    }
}
