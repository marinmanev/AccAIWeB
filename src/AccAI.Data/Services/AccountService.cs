using AccAI.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Data.Services;

public class AccountService(AccAIDbContext db)
{
    public Task<List<Account>> ListAsync(int companyId) =>
        db.Accounts.Where(a => a.CompanyId == companyId).OrderBy(a => a.Code).ToListAsync();

    public Task<Account> GetByCodeAsync(int companyId, string code) =>
        db.Accounts.SingleAsync(a => a.CompanyId == companyId && a.Code == code);

    /// <summary>
    /// Adds an analytical account under a synthetic one (e.g. 503.01 for a second bank account).
    /// The parent becomes a group account, so it must have no postings yet.
    /// </summary>
    public async Task<Account> AddSubAccountAsync(int parentId, string code, string name)
    {
        var parent = await db.Accounts.SingleAsync(a => a.Id == parentId);
        var errors = new List<string>();
        if (!code.StartsWith(parent.Code)) errors.Add($"Кодът трябва да започва с {parent.Code}.");
        if (code.Length <= parent.Code.Length) errors.Add("Кодът трябва да е по-дълъг от този на синтетичната сметка.");
        if (await db.Accounts.AnyAsync(a => a.CompanyId == parent.CompanyId && a.Code == code)) errors.Add("Сметка с този код съществува.");
        if (parent.AllowPosting && await db.JournalLines.AnyAsync(l => l.AccountId == parent.Id))
            errors.Add($"Сметка {parent.Code} вече има записвания и не може да стане групова.");
        if (string.IsNullOrWhiteSpace(name)) errors.Add("Въведете име.");
        if (errors.Count > 0) throw new ValidationFailedException(errors);

        var account = new Account
        {
            CompanyId = parent.CompanyId,
            Code = code,
            Name = name,
            Type = parent.Type,
            ParentId = parent.Id,
            RequiresContact = parent.RequiresContact,
        };
        parent.AllowPosting = false;
        db.Accounts.Add(account);
        await db.SaveChangesAsync();
        return account;
    }

    /// <summary>Adds template accounts that a company created with an older version of AccAI doesn't have yet.</summary>
    public async Task<Dictionary<string, Account>> EnsureTemplateAccountsAsync(int companyId)
    {
        var accounts = await db.Accounts.Where(a => a.CompanyId == companyId).ToDictionaryAsync(a => a.Code);
        var added = false;
        foreach (var item in AccAI.Core.Ledger.ChartOfAccountsTemplate.Items.Where(i => !accounts.ContainsKey(i.Code)))
        {
            var a = new Account { CompanyId = companyId, Code = item.Code, Name = item.Name, Type = item.Type, RequiresContact = item.RequiresContact };
            db.Accounts.Add(a);
            accounts[a.Code] = a;
            added = true;
        }
        if (!added) return accounts;
        await db.SaveChangesAsync();
        foreach (var item in AccAI.Core.Ledger.ChartOfAccountsTemplate.Items.Where(i => i.ParentCode != null))
        {
            var child = accounts[item.Code];
            if (child.ParentId != null || !accounts.TryGetValue(item.ParentCode!, out var parent)) continue;
            child.ParentId = parent.Id;
            // A group account can't take postings; only switch it if it has none yet.
            if (parent.AllowPosting && !await db.JournalLines.AnyAsync(l => l.AccountId == parent.Id)) parent.AllowPosting = false;
        }
        await db.SaveChangesAsync();
        return accounts;
    }
}
