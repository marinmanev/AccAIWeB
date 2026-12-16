using AccAI.Core.Banking;
using AccAI.Core.Entities;
using AccAI.Core.Ledger;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Data.Services;

public sealed record ImportedLine(BankTransaction Transaction, Payment? Payment, IReadOnlyList<MatchSuggestion> Suggestions, bool AlreadyImported)
{
    public bool FullyMatched => Payment != null && Payment.ContactId != null &&
                                Suggestions.Sum(s => s.Amount) == Math.Abs(Transaction.Amount) &&
                                Suggestions.All(s => s.Score >= PaymentMatcher.AutoAcceptScore);
}

public class PaymentService(AccAIDbContext db, LedgerService ledger)
{
    public Task<List<Payment>> ListAsync(int companyId, DateOnly from, DateOnly to, int? moneyAccountId = null) =>
        db.Payments.Include(p => p.Contact).Include(p => p.MoneyAccount).Include(p => p.Allocations)
            .Where(p => p.CompanyId == companyId && p.Date >= from && p.Date <= to && (moneyAccountId == null || p.MoneyAccountId == moneyAccountId))
            .OrderByDescending(p => p.Date).ThenByDescending(p => p.Id)
            .ToListAsync();

    public async Task<Payment> SaveDraftAsync(Payment payment)
    {
        if (payment.Status != PaymentStatus.Draft)
            throw new ValidationFailedException(new[] { "Осчетоводено плащане не може да се променя. Анулирайте го." });
        if (payment.Id == 0) db.Payments.Add(payment);
        await db.SaveChangesAsync();
        return payment;
    }

    /// <summary>Validates and posts: receipts Dt cash/bank, Ct counter account; disbursements the other way round.</summary>
    public async Task<Payment> PostAsync(int paymentId)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        var p = await db.Payments.Include(x => x.Allocations).Include(x => x.Contact).SingleAsync(x => x.Id == paymentId);
        if (p.Status != PaymentStatus.Draft) throw new ValidationFailedException(new[] { "Плащането вече е осчетоводено." });

        var errors = new List<string>();
        var money = await db.Accounts.FindAsync(p.MoneyAccountId);
        var counter = await db.Accounts.FindAsync(p.CounterAccountId);
        if (p.Amount <= 0) errors.Add("Сумата трябва да е положителна.");
        if (decimal.Round(p.Amount, 2) != p.Amount) errors.Add("Сумата е с повече от два знака след десетичната запетая.");
        if (money == null || money.Section != 5) errors.Add("Изберете сметка за каса или банка (раздел 5).");
        if (counter == null) errors.Add("Изберете кореспондираща сметка.");
        if (counter?.RequiresContact == true && p.ContactId == null) errors.Add($"Сметка {counter.Code} изисква контрагент.");
        if (p.Allocations.Sum(a => a.Amount) > p.Amount) errors.Add("Разпределената сума е по-голяма от плащането.");

        var open = (await OpenItemsAsync(p.CompanyId, p.Direction, p.ContactId)).ToDictionary(o => o.DocumentId);
        foreach (var a in p.Allocations)
        {
            if (a.Amount <= 0) errors.Add("Разпределените суми трябва да са положителни.");
            else if (!open.TryGetValue(a.DocumentId, out var item)) errors.Add("Документът не е отворен за плащане от този контрагент.");
            else if (a.Amount > item.Open) errors.Add($"Документ {item.Number}: остатъкът е {item.Open:N2}, а се разпределят {a.Amount:N2}.");
        }
        if (errors.Count > 0) throw new ValidationFailedException(errors);

        if (string.IsNullOrEmpty(p.Number) && money!.Code.StartsWith("50") && money.Code[..3] is "501" or "502")
            p.Number = await NextCashOrderNumberAsync(p.CompanyId, p.Direction, p.Date.Year);

        var moneyLine = new JournalLine { AccountId = money!.Id };
        var counterLine = new JournalLine { AccountId = counter!.Id, ContactId = p.ContactId };
        if (p.Direction == PaymentDirection.Receipt) { moneyLine.Debit = p.Amount; counterLine.Credit = p.Amount; }
        else { counterLine.Debit = p.Amount; moneyLine.Credit = p.Amount; }

        var entry = new JournalEntry
        {
            CompanyId = p.CompanyId,
            Date = p.Date,
            Description = $"{(p.Direction == PaymentDirection.Receipt ? "Получено" : "Платено")} {p.Contact?.Name} {p.Description}".Trim(),
            Lines = { moneyLine, counterLine },
        };
        await ledger.PostAsync(entry);
        p.JournalEntryId = entry.Id;
        p.Status = PaymentStatus.Posted;
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return p;
    }

    public async Task CancelAsync(int paymentId, DateOnly date, string reason)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        var p = await db.Payments.SingleAsync(x => x.Id == paymentId);
        if (p.Status != PaymentStatus.Posted) throw new ValidationFailedException(new[] { "Само осчетоводени плащания могат да се анулират." });
        await ledger.ReverseAsync(p.JournalEntryId!.Value, date, reason);
        p.Status = PaymentStatus.Cancelled;
        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }

    /// <summary>
    /// Posted invoices and debit notes that are not fully paid. Credit notes reduce the invoice they correct.
    /// Receipts pay sales documents; disbursements pay purchase documents.
    /// </summary>
    public async Task<List<OpenItem>> OpenItemsAsync(int companyId, PaymentDirection direction, int? contactId = null)
    {
        var docDirection = direction == PaymentDirection.Receipt ? DocumentDirection.Sale : DocumentDirection.Purchase;
        var docs = await db.Documents.Include(d => d.Contact)
            .Where(d => d.CompanyId == companyId && d.Direction == docDirection && d.Status == DocumentStatus.Posted &&
                        (contactId == null || d.ContactId == contactId))
            .ToListAsync();

        var paid = await (from a in db.PaymentAllocations
                          join p in db.Payments on a.PaymentId equals p.Id
                          where p.CompanyId == companyId && p.Status == PaymentStatus.Posted
                          select new { a.DocumentId, a.Amount }).ToListAsync();
        var paidByDoc = paid.GroupBy(x => x.DocumentId).ToDictionary(g => g.Key, g => g.Sum(x => x.Amount));
        var credited = docs.Where(d => d.Type == DocumentType.CreditNote && d.RelatedDocumentId != null)
            .GroupBy(d => d.RelatedDocumentId!.Value).ToDictionary(g => g.Key, g => g.Sum(d => d.TotalAmount));

        return docs
            .Where(d => d.Type is DocumentType.Invoice or DocumentType.DebitNote)
            .Select(d => new OpenItem(d.Id, d.Number, d.IssueDate, d.ContactId, d.Contact!.Name, d.Contact.Iban, d.Contact.Eik,
                d.TotalAmount - credited.GetValueOrDefault(d.Id), paidByDoc.GetValueOrDefault(d.Id), d.DueDate))
            .Where(o => o.Open > 0)
            .OrderBy(o => o.IssueDate).ThenBy(o => o.Number)
            .ToList();
    }

    /// <summary>
    /// Creates a draft payment for every statement line not imported before, with the contact and invoices it most likely pays.
    /// Nothing is posted: the accountant reviews the drafts, then posts them.
    /// </summary>
    public async Task<List<ImportedLine>> ImportStatementAsync(int companyId, int moneyAccountId, BankStatement statement)
    {
        var money = await db.Accounts.SingleAsync(a => a.Id == moneyAccountId && a.CompanyId == companyId);
        if (money.Section != 5) throw new ValidationFailedException(new[] { "Изберете банкова сметка (раздел 5)." });

        var accounts = await db.Accounts.Where(a => a.CompanyId == companyId).ToDictionaryAsync(a => a.Code);
        var contacts = await db.Contacts.Where(c => c.CompanyId == companyId && c.IsActive).ToListAsync();
        var ids = statement.Transactions.Select(t => t.TransactionId).ToList();
        var existing = (await db.Payments.Where(p => p.CompanyId == companyId && p.BankTransactionId != null && ids.Contains(p.BankTransactionId))
            .Select(p => p.BankTransactionId!).ToListAsync()).ToHashSet();

        var openByDirection = new Dictionary<PaymentDirection, List<OpenItem>>
        {
            [PaymentDirection.Receipt] = await OpenItemsAsync(companyId, PaymentDirection.Receipt),
            [PaymentDirection.Disbursement] = await OpenItemsAsync(companyId, PaymentDirection.Disbursement),
        };

        var result = new List<ImportedLine>();
        foreach (var t in statement.Transactions)
        {
            if (existing.Contains(t.TransactionId)) { result.Add(new ImportedLine(t, null, Array.Empty<MatchSuggestion>(), true)); continue; }

            var direction = t.Amount >= 0 ? PaymentDirection.Receipt : PaymentDirection.Disbursement;
            var open = openByDirection[direction];
            var suggestions = PaymentMatcher.Suggest(t, open);
            var contactId = suggestions.FirstOrDefault()?.Item.ContactId ?? FindContact(contacts, t)?.Id;

            var payment = new Payment
            {
                CompanyId = companyId,
                Direction = direction,
                Date = t.BookingDate,
                Number = t.TransactionId.Length <= 40 ? t.TransactionId : t.TransactionId[..40],
                MoneyAccountId = money.Id,
                CounterAccountId = accounts[direction == PaymentDirection.Receipt ? ChartOfAccountsTemplate.Codes.Customers : ChartOfAccountsTemplate.Codes.Suppliers].Id,
                ContactId = contactId,
                Amount = Math.Abs(t.Amount),
                Description = t.Reference ?? "",
                BankTransactionId = t.TransactionId,
                CounterpartyIban = t.CounterpartyIban,
                Allocations = suggestions.Where(s => s.Item.ContactId == contactId)
                    .Select(s => new PaymentAllocation { DocumentId = s.Item.DocumentId, Amount = s.Amount }).ToList(),
            };
            db.Payments.Add(payment);

            // Keep later lines in the same statement from claiming the same open amount.
            foreach (var s in suggestions.Where(s => s.Item.ContactId == contactId))
            {
                var i = open.FindIndex(o => o.DocumentId == s.Item.DocumentId);
                open[i] = open[i] with { Paid = open[i].Paid + s.Amount };
            }
            result.Add(new ImportedLine(t, payment, suggestions, false));
        }
        await db.SaveChangesAsync();
        return result;
    }

    private static Contact? FindContact(List<Contact> contacts, BankTransaction t)
    {
        static string N(string? s) => new string((s ?? "").Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        if (!string.IsNullOrEmpty(t.CounterpartyIban))
        {
            var byIban = contacts.FirstOrDefault(c => N(c.Iban) == N(t.CounterpartyIban));
            if (byIban != null) return byIban;
        }
        if (!string.IsNullOrEmpty(t.Reference))
        {
            var byEik = contacts.FirstOrDefault(c => !string.IsNullOrEmpty(c.Eik) && t.Reference.Contains(c.Eik));
            if (byEik != null) return byEik;
        }
        return null;
    }

    private async Task<string> NextCashOrderNumberAsync(int companyId, PaymentDirection direction, int year)
    {
        var start = new DateOnly(year, 1, 1);
        var end = new DateOnly(year, 12, 31);
        var count = await db.Payments.CountAsync(p => p.CompanyId == companyId && p.Direction == direction && p.Date >= start && p.Date <= end &&
                                                     p.Status != PaymentStatus.Draft && p.BankTransactionId == null &&
                                                     (p.MoneyAccount!.Code.StartsWith("501") || p.MoneyAccount.Code.StartsWith("502")));
        return $"{(direction == PaymentDirection.Receipt ? "ПКО" : "РКО")}-{count + 1:000000}";
    }
}
