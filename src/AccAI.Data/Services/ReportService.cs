using AccAI.Core.Entities;
using AccAI.Core.Ledger;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Data.Services;

public sealed record AgingRow(string Contact, string Document, DateOnly IssueDate, DateOnly DueDate, int DaysOverdue,
    decimal NotDue, decimal Days1To30, decimal Days31To60, decimal Days61To90, decimal Over90)
{
    public decimal Total => NotDue + Days1To30 + Days31To60 + Days61To90 + Over90;
}

public sealed record ContactBalanceRow(string Contact, string? Eik, decimal Debit, decimal Credit, decimal Balance);

public sealed record DocumentRegisterRow(DateOnly Date, string Type, string Number, string Contact, string? VatNumber,
    decimal Net, decimal Vat, decimal Total, string Status);

public class ReportService(AccAIDbContext db)
{
    /// <summary>Unpaid invoices by how long they are overdue. Without a due date, the issue date counts.</summary>
    public async Task<List<AgingRow>> AgingAsync(int companyId, PaymentDirection direction, DateOnly asOf)
    {
        var items = await new PaymentService(db, new LedgerService(db)).OpenItemsAsync(companyId, direction);
        return items.Where(i => i.IssueDate <= asOf).Select(i =>
        {
            var due = i.DueDate ?? i.IssueDate;
            var days = asOf.DayNumber - due.DayNumber;
            var o = i.Open;
            return new AgingRow(i.ContactName, i.Number, i.IssueDate, due, Math.Max(days, 0),
                days <= 0 ? o : 0, days is >= 1 and <= 30 ? o : 0, days is >= 31 and <= 60 ? o : 0,
                days is >= 61 and <= 90 ? o : 0, days > 90 ? o : 0);
        })
        .OrderBy(r => r.Contact).ThenBy(r => r.DueDate).ToList();
    }

    /// <summary>Balance per contact on an account (e.g. 411 or 401) from the ledger, up to a date.</summary>
    public async Task<List<ContactBalanceRow>> ContactBalancesAsync(int companyId, string accountCode, DateOnly asOf)
    {
        var rows = await (from l in db.JournalLines
                          join e in db.JournalEntries on l.JournalEntryId equals e.Id
                          join a in db.Accounts on l.AccountId equals a.Id
                          where e.CompanyId == companyId && e.Date <= asOf && a.Code.StartsWith(accountCode)
                          select new { Name = l.Contact != null ? l.Contact.Name : "(без контрагент)", Eik = l.Contact != null ? l.Contact.Eik : null, l.Debit, l.Credit })
                         .ToListAsync();
        return rows.GroupBy(r => new { r.Name, r.Eik })
            .Select(g => new ContactBalanceRow(g.Key.Name, g.Key.Eik, g.Sum(r => r.Debit), g.Sum(r => r.Credit), g.Sum(r => r.Debit - r.Credit)))
            .Where(r => r.Balance != 0)
            .OrderBy(r => r.Contact).ToList();
    }

    /// <summary>All sales or purchase documents of a period, as a register.</summary>
    public async Task<List<DocumentRegisterRow>> DocumentRegisterAsync(int companyId, DocumentDirection direction, DateOnly from, DateOnly to)
    {
        var docs = await db.Documents.Include(d => d.Contact)
            .Where(d => d.CompanyId == companyId && d.Direction == direction && d.Status != DocumentStatus.Draft &&
                        d.TaxEventDate >= from && d.TaxEventDate <= to)
            .OrderBy(d => d.TaxEventDate).ThenBy(d => d.Number).ToListAsync();
        return docs.Select(d => new DocumentRegisterRow(d.TaxEventDate, DocumentService.TypeName(d.Type), d.Number, d.Contact!.Name,
            d.Contact.VatNumber, d.Sign * d.NetAmount, d.Sign * d.VatAmount, d.Sign * d.TotalAmount,
            d.Status == DocumentStatus.Cancelled ? "Анулиран" : "")).ToList();
    }

    /// <summary>Every journal line of a period with its entry, for the general journal (хронологичен регистър).</summary>
    public async Task<List<JournalRow>> GeneralJournalAsync(int companyId, DateOnly start, DateOnly end) =>
        (await (from l in db.JournalLines
                join e in db.JournalEntries on l.JournalEntryId equals e.Id
                join a in db.Accounts on l.AccountId equals a.Id
                where e.CompanyId == companyId && e.Date >= start && e.Date <= end
                orderby e.Date, e.Number, l.Id
                select new { e.Date, e.Number, e.Description, a.Code, Contact = l.Contact != null ? l.Contact.Name : null, l.Debit, l.Credit })
            .ToListAsync())
        .Select(r => new JournalRow(r.Date, r.Number, r.Description, r.Code, r.Contact, r.Debit, r.Credit)).ToList();
}

public sealed record JournalRow(DateOnly Date, int Entry, string Description, string Account, string? Contact, decimal Debit, decimal Credit);
