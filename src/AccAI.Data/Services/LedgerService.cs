using AccAI.Core.Entities;
using AccAI.Core.Ledger;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Data.Services;

public class LedgerService(AccAIDbContext db)
{
    /// <summary>Validates, numbers and saves an entry. Posted entries are never edited, only reversed.</summary>
    public async Task<JournalEntry> PostAsync(JournalEntry entry, bool ignoreLock = false)
    {
        var year = await db.FiscalYears.FirstOrDefaultAsync(f =>
            f.CompanyId == entry.CompanyId && f.StartDate <= entry.Date && f.EndDate >= entry.Date);
        if (year == null)
            throw new ValidationFailedException(new[] { $"Няма открита финансова година за {entry.Date:dd.MM.yyyy}." });

        var ids = entry.Lines.Select(l => l.AccountId).Distinct().ToList();
        var accounts = await db.Accounts.Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id);
        var errors = EntryValidator.Validate(entry, accounts, year, ignoreLock);
        if (errors.Count > 0) throw new ValidationFailedException(errors);

        entry.FiscalYearId = year.Id;
        entry.Number = (await db.JournalEntries.Where(e => e.FiscalYearId == year.Id).MaxAsync(e => (int?)e.Number) ?? 0) + 1;
        entry.CreatedBy = db.CurrentUserName;
        entry.CreatedAtUtc = DateTime.UtcNow;
        db.JournalEntries.Add(entry);
        await db.SaveChangesAsync();
        return entry;
    }

    /// <summary>Posts a reversing entry (сторно) with debit and credit swapped.</summary>
    public async Task<JournalEntry> ReverseAsync(int entryId, DateOnly date, string? reason = null, bool ignoreLock = false)
    {
        var original = await db.JournalEntries.Include(e => e.Lines).SingleAsync(e => e.Id == entryId);
        if (original.IsReversed) throw new ValidationFailedException(new[] { $"Статия {original.Number} вече е сторнирана." });
        if (original.ReversesEntryId != null) throw new ValidationFailedException(new[] { "Сторно статия не може да се сторнира." });

        var reversal = new JournalEntry
        {
            CompanyId = original.CompanyId,
            Date = date,
            Description = $"Сторно на статия {original.Number}" + (string.IsNullOrWhiteSpace(reason) ? "" : $": {reason}"),
            DocumentId = original.DocumentId,
            ReversesEntryId = original.Id,
            IsClosing = original.IsClosing,
            Lines = original.Lines.Select(l => new JournalLine
            {
                AccountId = l.AccountId,
                ContactId = l.ContactId,
                Debit = l.Credit,
                Credit = l.Debit,
                Note = l.Note,
            }).ToList(),
        };
        original.IsReversed = true;
        return await PostAsync(reversal, ignoreLock);
    }

    /// <summary>
    /// Trial balance (оборотна ведомост) for a period. Group accounts show the sum of their children.
    /// Sums run in memory because SQLite stores decimals as text.
    /// </summary>
    public async Task<List<TrialBalanceRow>> TrialBalanceAsync(int companyId, DateOnly from, DateOnly to)
    {
        var accounts = await db.Accounts.Where(a => a.CompanyId == companyId).ToListAsync();
        var lines = await (from l in db.JournalLines
                           join e in db.JournalEntries on l.JournalEntryId equals e.Id
                           where e.CompanyId == companyId && e.Date <= to
                           select new { l.AccountId, e.Date, l.Debit, l.Credit }).ToListAsync();

        var totals = accounts.ToDictionary(a => a.Id, _ => new decimal[4]); // opening Dt, opening Ct, turnover Dt, turnover Ct
        foreach (var l in lines)
        {
            var t = totals[l.AccountId];
            if (l.Date < from) { t[0] += l.Debit; t[1] += l.Credit; }
            else { t[2] += l.Debit; t[3] += l.Credit; }
        }

        // Roll leaf totals up to their group accounts.
        var byId = accounts.ToDictionary(a => a.Id);
        foreach (var a in accounts.Where(a => a.AllowPosting))
        {
            var parentId = a.ParentId;
            while (parentId is { } pid)
            {
                for (int i = 0; i < 4; i++) totals[pid][i] += totals[a.Id][i];
                parentId = byId[pid].ParentId;
            }
        }

        return accounts
            .Where(a => totals[a.Id].Any(v => v != 0))
            .OrderBy(a => a.Code, StringComparer.Ordinal)
            .Select(a =>
            {
                var t = totals[a.Id];
                var (od, oc) = TrialBalanceRow.Net(t[0], t[1]);
                var (cd, cc) = TrialBalanceRow.Net(t[0] + t[2], t[1] + t[3]);
                return new TrialBalanceRow(a.Code, a.Name, od, oc, t[2], t[3], cd, cc);
            })
            .ToList();
    }

    /// <summary>Movements on one account with a running balance (debit positive). The first row is the opening balance.</summary>
    public async Task<List<AccountCardRow>> AccountCardAsync(int accountId, DateOnly from, DateOnly to, int? contactId = null)
    {
        var rows = await (from l in db.JournalLines
                          join e in db.JournalEntries on l.JournalEntryId equals e.Id
                          where l.AccountId == accountId && e.Date <= to && (contactId == null || l.ContactId == contactId)
                          orderby e.Date, e.Number
                          select new { e.Date, e.Number, e.Description, Contact = l.Contact != null ? l.Contact.Name : null, l.Debit, l.Credit })
                         .ToListAsync();

        var opening = rows.Where(r => r.Date < from).Sum(r => r.Debit - r.Credit);
        var result = new List<AccountCardRow> { new(from, 0, "Начално салдо", null, 0, 0, opening) };
        var balance = opening;
        foreach (var r in rows.Where(r => r.Date >= from))
        {
            balance += r.Debit - r.Credit;
            result.Add(new AccountCardRow(r.Date, r.Number, r.Description, r.Contact, r.Debit, r.Credit, balance));
        }
        return result;
    }
}
