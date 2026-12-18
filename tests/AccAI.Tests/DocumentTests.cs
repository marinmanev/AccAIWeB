using AccAI.Core.Documents;
using AccAI.Core.Entities;
using AccAI.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Tests;

public class DocumentTests
{
    private static readonly DateOnly Day = new(2026, 3, 10);

    [Fact]
    public void VatIsRoundedPerRateNotPerLine()
    {
        var doc = new Document
        {
            Lines =
            {
                new DocumentLine { Quantity = 1, UnitPrice = 0.03m, VatRate = 20 },
                new DocumentLine { Quantity = 1, UnitPrice = 0.03m, VatRate = 20 },
                new DocumentLine { Quantity = 3, UnitPrice = 10m, DiscountPercent = 10, VatRate = 9 },
            },
        };
        DocumentCalculator.Recalculate(doc);
        Assert.Equal(27.06m, doc.NetAmount);
        Assert.Equal(0.01m + 2.43m, doc.VatAmount); // 0.06 * 20% = 0.012 -> 0.01; 27 * 9% = 2.43
        Assert.Equal(doc.NetAmount + doc.VatAmount, doc.TotalAmount);
    }

    [Fact]
    public async Task NinePercentVatRequiresAnEligibleLegalCategory()
    {
        await using var t = await TestDb.CreateAsync();
        var customer = await t.AddContactAsync();
        var doc = await Sale(t, customer, 100m, 9m);
        await t.Documents.SaveDraftAsync(doc);

        var error = await Assert.ThrowsAsync<ValidationFailedException>(() => t.Documents.PostAsync(doc.Id));
        Assert.Contains(error.Errors, x => x.Contains("ставката 9% изисква основание"));
    }

    [Fact]
    public async Task NinePercentVatCanBePostedWithAnEligibleAccommodationCategory()
    {
        await using var t = await TestDb.CreateAsync();
        var customer = await t.AddContactAsync();
        var doc = await Sale(t, customer, 100m, 9m);
        doc.Lines.Single().ReducedVatCategory = ReducedVatCategory.Accommodation;
        await t.Documents.SaveDraftAsync(doc);

        await t.Documents.PostAsync(doc.Id);

        Assert.Equal(9m, doc.VatAmount);
    }

    [Fact]
    public void Money_rounding_is_midpoint_away_from_zero()
    {
        Assert.Equal(1.01m, DocumentCalculator.Round(1.005m));
        Assert.Equal(-1.01m, DocumentCalculator.Round(-1.005m));
        Assert.Equal(1.00m, DocumentCalculator.Round(1.004m));
        Assert.Equal(-1.00m, DocumentCalculator.Round(-1.004m));
    }

    [Fact]
    public async Task SalesNumbersAreUniquePerCompanyAcrossInvoicesAndCreditNotes()
    {
        await using var t = await TestDb.CreateAsync();
        var customer = await t.AddContactAsync();

        var invoice = await Sale(t, customer, 100m, 20m);
        invoice.Number = "0000000042";
        await t.Documents.SaveDraftAsync(invoice);

        var creditNote = await Sale(t, customer, 10m, 20m);
        creditNote.Type = DocumentType.CreditNote;
        creditNote.RelatedDocumentId = invoice.Id;
        creditNote.Number = invoice.Number;

        await Assert.ThrowsAsync<DbUpdateException>(() => t.Documents.SaveDraftAsync(creditNote));
    }

    [Fact]
    public void InvoiceNumbersAreTenDigits()
    {
        Assert.Equal("0000000001", InvoiceNumber.Next(null));
        Assert.Equal("0000000124", InvoiceNumber.Next("0000000123"));
        Assert.False(InvoiceNumber.IsValid("123"));
        Assert.False(InvoiceNumber.IsValid("0000000000"));
    }

    [Fact]
    public async Task SalesInvoicePostsCustomerRevenueAndVat()
    {
        await using var t = await TestDb.CreateAsync();
        var customer = await t.AddContactAsync();
        var doc = await t.Documents.SaveDraftAsync(await Sale(t, customer, 100m, 20));

        await t.Documents.PostAsync(doc.Id);

        Assert.Equal("0000000001", doc.Number);
        Assert.Equal(DocumentStatus.Posted, doc.Status);
        var lines = await LinesOf(t, doc);
        Assert.Equal(120m, lines["411"].Debit);
        Assert.Equal(customer.Id, lines["411"].ContactId);
        Assert.Equal(100m, lines["703"].Credit);
        Assert.Equal(20m, lines["4532"].Credit);

        var second = await t.Documents.SaveDraftAsync(await Sale(t, customer, 50m, 20));
        await t.Documents.PostAsync(second.Id);
        Assert.Equal("0000000002", second.Number);
    }

    [Fact]
    public async Task CreditNoteSwapsSides()
    {
        await using var t = await TestDb.CreateAsync();
        var customer = await t.AddContactAsync();
        var invoice = await t.Documents.SaveDraftAsync(await Sale(t, customer, 100m, 20));
        await t.Documents.PostAsync(invoice.Id);

        var note = await Sale(t, customer, 10m, 20);
        note.Type = DocumentType.CreditNote;
        note.RelatedDocumentId = invoice.Id;
        await t.Documents.SaveDraftAsync(note);
        await t.Documents.PostAsync(note.Id);

        var lines = await LinesOf(t, note);
        Assert.Equal(12m, lines["411"].Credit);
        Assert.Equal(10m, lines["703"].Debit);
        Assert.Equal(2m, lines["4532"].Debit);
    }

    [Fact]
    public async Task PurchaseReclaimsVatOnlyWhenRegistered()
    {
        await using var reg = await TestDb.CreateAsync();
        var lines = await PostPurchase(reg);
        Assert.Equal(100m, lines["602"].Debit);
        Assert.Equal(20m, lines["4531"].Debit);
        Assert.Equal(120m, lines["401"].Credit);

        await using var nonReg = await TestDb.CreateAsync(vatRegistered: false);
        lines = await PostPurchase(nonReg);
        Assert.Equal(120m, lines["602"].Debit);
        Assert.False(lines.ContainsKey("4531"));
    }

    [Fact]
    public async Task NonRegisteredCompanyCannotChargeVat()
    {
        await using var t = await TestDb.CreateAsync(vatRegistered: false);
        var customer = await t.AddContactAsync();
        var doc = await t.Documents.SaveDraftAsync(await Sale(t, customer, 100m, 20));
        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => t.Documents.PostAsync(doc.Id));
        Assert.Contains(ex.Errors, e => e.Contains("не е регистрирана"));
    }

    [Fact]
    public async Task IntraCommunitySupplyInvoiceMayBeIssuedUntilFifteenthOfFollowingMonth()
    {
        await using var t = await TestDb.CreateAsync();
        var customer = await t.Contacts.SaveAsync(new Contact
        {
            CompanyId = t.Company.Id, Name = "Muster GmbH", Country = "DE", VatNumber = "DE123456789",
            IsCustomer = true,
        });
        var doc = await Sale(t, customer, 100m, 0m);
        doc.VatTreatment = VatTreatment.IntraEuSupply;
        doc.VatExemptionReason = "чл. 53, ал. 1 ЗДДС";
        doc.IssueDate = new DateOnly(2026, 4, 15);

        await t.Documents.SaveDraftAsync(doc);
        await t.Documents.PostAsync(doc.Id);

        Assert.Equal(DocumentStatus.Posted, doc.Status);
    }

    [Fact]
    public async Task IntraCommunitySupplyInvoiceAfterFifteenthOfFollowingMonthIsRejected()
    {
        await using var t = await TestDb.CreateAsync();
        var customer = await t.Contacts.SaveAsync(new Contact
        {
            CompanyId = t.Company.Id, Name = "Muster GmbH", Country = "DE", VatNumber = "DE123456789",
            IsCustomer = true,
        });
        var doc = await Sale(t, customer, 100m, 0m);
        doc.VatTreatment = VatTreatment.IntraEuSupply;
        doc.VatExemptionReason = "чл. 53, ал. 1 ЗДДС";
        doc.IssueDate = new DateOnly(2026, 4, 16);
        await t.Documents.SaveDraftAsync(doc);

        var error = await Assert.ThrowsAsync<ValidationFailedException>(() => t.Documents.PostAsync(doc.Id));
        Assert.Contains(error.Errors, x => x.Contains("15-о число"));
    }

    [Fact]
    public async Task DomesticSalesInvoiceKeepsTheGeneralFiveDayDeadline()
    {
        await using var t = await TestDb.CreateAsync();
        var customer = await t.AddContactAsync();
        var doc = await Sale(t, customer, 100m, 20m);
        doc.IssueDate = doc.TaxEventDate.AddDays(6);
        await t.Documents.SaveDraftAsync(doc);

        var error = await Assert.ThrowsAsync<ValidationFailedException>(() => t.Documents.PostAsync(doc.Id));
        Assert.Contains(error.Errors, x => x.Contains("до 5 дни"));
    }

    [Fact]
    public async Task DuplicateSupplierInvoiceIsRejected()
    {
        await using var t = await TestDb.CreateAsync();
        await PostPurchase(t);
        var supplier = t.Db.Contacts.Single();
        var dup = await t.Documents.SaveDraftAsync(await Purchase(t, supplier));
        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => t.Documents.PostAsync(dup.Id));
        Assert.Contains(ex.Errors, e => e.Contains("вече е въведен"));
    }

    [Fact]
    public async Task CancelReversesEntryAndKeepsNumber()
    {
        await using var t = await TestDb.CreateAsync();
        var customer = await t.AddContactAsync();
        var doc = await t.Documents.SaveDraftAsync(await Sale(t, customer, 100m, 20));
        await t.Documents.PostAsync(doc.Id);

        await t.Documents.CancelAsync(doc.Id, Day, "грешен клиент");
        Assert.Equal(DocumentStatus.Cancelled, doc.Status);
        var tb = await t.Ledger.TrialBalanceAsync(t.Company.Id, new(2026, 1, 1), new(2026, 12, 31));
        Assert.All(tb, r => Assert.Equal(0, r.ClosingDebit + r.ClosingCredit));

        var next = await t.Documents.SaveDraftAsync(await Sale(t, customer, 1m, 20));
        await t.Documents.PostAsync(next.Id);
        Assert.Equal("0000000002", next.Number);
    }

    [Fact]
    public async Task AuditLogRecordsChanges()
    {
        await using var t = await TestDb.CreateAsync();
        await t.AddContactAsync();
        Assert.Contains(t.Db.AuditLog, a => a.EntityType == nameof(Contact) && a.Action == "Added" && a.CompanyId == t.Company.Id);
    }

    private static async Task<Document> Sale(TestDb t, Contact customer, decimal price, decimal rate) => new()
    {
        CompanyId = t.Company.Id,
        Direction = DocumentDirection.Sale,
        Type = DocumentType.Invoice,
        IssueDate = Day,
        TaxEventDate = Day,
        ContactId = customer.Id,
        VatExemptionReason = rate == 0 ? "чл. 113, ал. 9 ЗДДС" : null,
        Lines = { new DocumentLine { Description = "Счетоводни услуги", Quantity = 1, UnitPrice = price, VatRate = rate, AccountId = (await t.Acc("703")).Id } },
    };

    private static async Task<Document> Purchase(TestDb t, Contact supplier) => new()
    {
        CompanyId = t.Company.Id,
        Direction = DocumentDirection.Purchase,
        Type = DocumentType.Invoice,
        Number = "0000004711",
        IssueDate = Day,
        TaxEventDate = Day,
        ContactId = supplier.Id,
        Lines = { new DocumentLine { Description = "Наем", Quantity = 1, UnitPrice = 100m, VatRate = 20, AccountId = (await t.Acc("602")).Id } },
    };

    private static async Task<Dictionary<string, JournalLine>> PostPurchase(TestDb t)
    {
        var supplier = await t.AddContactAsync("Доставчик ООД", "200000002");
        var doc = await t.Documents.SaveDraftAsync(await Purchase(t, supplier));
        await t.Documents.PostAsync(doc.Id);
        return await LinesOf(t, doc);
    }

    private static async Task<Dictionary<string, JournalLine>> LinesOf(TestDb t, Document doc) =>
        await t.Db.JournalLines.Include(l => l.Account)
            .Where(l => l.JournalEntryId == doc.JournalEntryId)
            .ToDictionaryAsync(l => l.Account!.Code);
}
