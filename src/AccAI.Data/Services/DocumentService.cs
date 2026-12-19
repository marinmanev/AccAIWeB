using AccAI.Core.Documents;
using AccAI.Core.Entities;
using System.Data;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Data.Services;

public class DocumentService(AccAIDbContext db, LedgerService ledger)
{
    public Task<List<Document>> ListAsync(int companyId, DocumentDirection direction, DateOnly from, DateOnly to) =>
        db.Documents.Include(d => d.Contact)
            .Where(d => d.CompanyId == companyId && d.Direction == direction && d.IssueDate >= from && d.IssueDate <= to)
            .OrderByDescending(d => d.IssueDate).ThenByDescending(d => d.Number)
            .ToListAsync();

    public Task<Document> GetAsync(int id) =>
        db.Documents.Include(d => d.Lines).Include(d => d.Contact).SingleAsync(d => d.Id == id);

    /// <summary>Saves a draft. Drafts can be changed freely; they don't touch the books.</summary>
    public async Task<Document> SaveDraftAsync(Document doc)
    {
        if (doc.Status != DocumentStatus.Draft)
            throw new ValidationFailedException(new[] { "Осчетоводен документ не може да се променя. Издайте известие или го анулирайте." });
        DocumentCalculator.Recalculate(doc);
        if (doc.Id == 0) db.Documents.Add(doc);
        await db.SaveChangesAsync();
        return doc;
    }

    /// <summary>
    /// Numbers a sales document, validates it and posts its journal entry, all in one transaction.
    /// Invoices, debit notes and credit notes share one number sequence per company.
    /// </summary>
    public async Task<Document> PostAsync(int documentId)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var doc = await GetAsync(documentId);
        if (doc.Status != DocumentStatus.Draft) throw new ValidationFailedException(new[] { "Документът вече е осчетоводен." });
        var company = await db.Companies.SingleAsync(c => c.Id == doc.CompanyId);

        DocumentCalculator.Recalculate(doc);
        if (doc.Direction == DocumentDirection.Sale && doc.Type != DocumentType.Protocol && string.IsNullOrEmpty(doc.Number))
            doc.Number = await NextSalesNumberAsync(doc.CompanyId);

        var errors = DocumentValidator.Validate(doc, company).ToList();
        if (doc.Direction == DocumentDirection.Purchase &&
            await db.Documents.AnyAsync(d => d.Id != doc.Id && d.CompanyId == doc.CompanyId && d.Direction == DocumentDirection.Purchase &&
                                             d.ContactId == doc.ContactId && d.Type == doc.Type && d.Number == doc.Number &&
                                             d.Status != DocumentStatus.Cancelled))
            errors.Add("Този документ на доставчика вече е въведен.");
        if (errors.Count > 0) throw new ValidationFailedException(errors);

        var inventory = new InventoryService(db);
        var (movements, costLines) = await inventory.PlanForDocumentAsync(doc, company);

        var accounts = await db.Accounts.Where(a => a.CompanyId == doc.CompanyId).ToDictionaryAsync(a => a.Code);
        var entry = new JournalEntry
        {
            CompanyId = doc.CompanyId,
            Date = doc.TaxEventDate,
            Description = $"{TypeName(doc.Type)} {doc.Number} {doc.Contact?.Name}".Trim(),
            DocumentId = doc.Id,
            Lines = PostingRules.BuildLines(doc, company, code => accounts[code]).Concat(costLines).ToList(),
        };
        await ledger.PostAsync(entry);
        foreach (var m in movements) m.JournalEntryId = entry.Id;
        db.StockMovements.AddRange(movements);

        doc.JournalEntryId = entry.Id;
        doc.Status = DocumentStatus.Posted;
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return doc;
    }

    /// <summary>Cancels a posted document by reversing its entry. The number stays used, as the law requires.</summary>
    public async Task CancelAsync(int documentId, DateOnly date, string reason)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        var doc = await db.Documents.SingleAsync(d => d.Id == documentId);
        if (doc.Status != DocumentStatus.Posted) throw new ValidationFailedException(new[] { "Само осчетоводени документи могат да се анулират." });
        if (string.IsNullOrWhiteSpace(reason)) throw new ValidationFailedException(new[] { "Посочете причина за анулирането." });

        await ledger.ReverseAsync(doc.JournalEntryId!.Value, date, reason);
        await new InventoryService(db).ReverseDocumentAsync(doc.Id, date);
        doc.Status = DocumentStatus.Cancelled;
        doc.CancelledOn = date;
        doc.Note = string.IsNullOrEmpty(doc.Note) ? $"Анулиран: {reason}" : $"{doc.Note}\nАнулиран: {reason}";
        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }

    public async Task<string> NextSalesNumberAsync(int companyId)
    {
        var numbers = await db.Documents
            .Where(d => d.CompanyId == companyId && d.Direction == DocumentDirection.Sale && d.Type != DocumentType.Protocol && d.Number != "")
            .Select(d => d.Number).ToListAsync();
        return InvoiceNumber.Next(numbers.Count == 0 ? null : numbers.Max(StringComparer.Ordinal));
    }

    public static string TypeName(DocumentType type) => type switch
    {
        DocumentType.Invoice => "Фактура",
        DocumentType.DebitNote => "Дебитно известие",
        DocumentType.CreditNote => "Кредитно известие",
        DocumentType.Protocol => "Протокол",
        _ => type.ToString(),
    };
}
