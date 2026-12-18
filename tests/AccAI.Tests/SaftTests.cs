using System.Xml.Linq;
using AccAI.Core.Entities;
using AccAI.Data.Saft;
using AccAI.Data.Services;

namespace AccAI.Tests;

public class SaftTests
{
    private static readonly DateOnly Day = new(2026, 3, 10);
    private static readonly XNamespace N = SaftExporter.Ns;

    [Fact]
    public async Task MonthlyFileIsValidAgainstNapSchema()
    {
        await using var t = await TestDb.CreateAsync();
        t.Company.Manager = "Иван Петров";
        t.Company.City = "София";
        t.Company.Iban = "BG80BNBG96611020345678";
        await t.Db.SaveChangesAsync();
        var customer = await t.AddContactAsync();
        var supplier = await t.AddContactAsync("Доставчик ООД", "200000002");

        var sale = new Document
        {
            CompanyId = t.Company.Id, Direction = DocumentDirection.Sale, Type = DocumentType.Invoice, IssueDate = Day, TaxEventDate = Day,
            ContactId = customer.Id,
            Lines =
            {
                new DocumentLine { Description = "Счетоводни услуги", Quantity = 2, Unit = "ч", UnitPrice = 50m, VatRate = 20, AccountId = (await t.Acc("703")).Id },
                new DocumentLine { Description = "Книга", Quantity = 1, UnitPrice = 10m, VatRate = 9, ReducedVatCategory = ReducedVatCategory.BooksAndPeriodicals, AccountId = (await t.Acc("703")).Id },
            },
        };
        await t.Documents.SaveDraftAsync(sale);
        await t.Documents.PostAsync(sale.Id);
        var purchase = new Document
        {
            CompanyId = t.Company.Id, Direction = DocumentDirection.Purchase, Type = DocumentType.Invoice, Number = "0000000555",
            IssueDate = Day, TaxEventDate = Day, ContactId = supplier.Id,
            Lines = { new DocumentLine { Description = "Наем", Quantity = 1, UnitPrice = 300m, VatRate = 20, AccountId = (await t.Acc("602")).Id } },
        };
        await t.Documents.SaveDraftAsync(purchase);
        await t.Documents.PostAsync(purchase.Id);

        var payments = new PaymentService(t.Db, t.Ledger);
        var p = await payments.SaveDraftAsync(new Payment
        {
            CompanyId = t.Company.Id, Direction = PaymentDirection.Receipt, Date = Day.AddDays(3),
            MoneyAccountId = (await t.Acc("503")).Id, CounterAccountId = (await t.Acc("411")).Id, ContactId = customer.Id, Amount = 50m,
            Allocations = { new PaymentAllocation { DocumentId = sale.Id, Amount = 50m } },
        });
        await payments.PostAsync(p.Id);

        var xml = await new SaftExporter(t.Db).MonthlyAsync(t.Company.Id, 2026, 3, new DateOnly(2026, 4, 5));
        var errors = SaftExporter.Validate(xml);
        Assert.True(errors.Count == 0, string.Join("\n", errors));

        var doc = XDocument.Load(new MemoryStream(xml));
        var gl = doc.Root!.Element(N + "GeneralLedgerEntries")!;
        Assert.Equal("3", gl.Element(N + "NumberOfEntries")!.Value);
        Assert.Equal(gl.Element(N + "TotalDebit")!.Value, gl.Element(N + "TotalCredit")!.Value);
        var invoice = doc.Descendants(N + "SalesInvoices").Single().Element(N + "Invoice")!;
        Assert.Equal("0000000001", invoice.Element(N + "InvoiceNo")!.Value);
        Assert.Equal(new[] { "100211", "100213" }, invoice.Elements(N + "InvoiceLine").Select(l => l.Element(N + "TaxInformation")!.Element(N + "TaxCode")!.Value));
        Assert.Equal("HUR", invoice.Element(N + "InvoiceLine")!.Element(N + "InvoiceUOM")!.Value);
        Assert.Equal("100331", doc.Descendants(N + "PurchaseInvoices").Single().Descendants(N + "TaxCode").First().Value);
        var account411 = doc.Descendants(N + "Account").Single(a => a.Element(N + "AccountID")!.Value == "411");
        Assert.Equal("80.90", account411.Element(N + "ClosingDebitBalance")!.Value); // 130.90 invoiced - 50 paid
    }

    [Fact]
    public void AccountAndUnitCodes()
    {
        Assert.Equal("4611", SaftExporter.NapAccount("4611"));
        Assert.Equal("50311", SaftExporter.NapAccount("503112"));
        Assert.Equal("411", SaftExporter.NapAccount("411-1"));
        Assert.Equal("H87", SaftExporter.UnitCode("бр."));
        Assert.Equal("KGM", SaftExporter.UnitCode("кг"));
    }
}

public class NapSchemaStoreTests
{
    [Fact]
    public void UserLoadedSchemaIsCheckedAndUsed()
    {
        var folder = Path.Combine(Path.GetTempPath(), "accai-nap-" + Guid.NewGuid().ToString("N"));
        var old = NapSchemaStore.Folder;
        NapSchemaStore.Folder = folder;
        try
        {
            Assert.False(NapSchemaStore.Info().UserLoaded);
            Assert.Equal("a152c5d02f359d7d1c132121d82db63492eed23cf0475b85f27069a2074d188f", NapSchemaStore.Info().Sha256);

            var bad = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".xsd");
            File.WriteAllText(bad, "<root/>");
            Assert.NotEmpty(NapSchemaStore.Install(bad));
            Assert.False(NapSchemaStore.HasUserSchema);

            var good = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".xsd");
            File.WriteAllBytes(good, NapSchemaStore.SchemaBytes());
            Assert.Empty(NapSchemaStore.Install(good));
            Assert.True(NapSchemaStore.Info().UserLoaded);
            NapSchemaStore.RemoveUserSchema();
            Assert.False(NapSchemaStore.HasUserSchema);
        }
        finally
        {
            NapSchemaStore.Folder = old;
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }
}
