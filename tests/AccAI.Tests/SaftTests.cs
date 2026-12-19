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
        SetOwnership(t.Company);
        await t.Db.SaveChangesAsync();
        var sale = await AddMonthAsync(t);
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

    private static async Task<(SaftMonthActivity Activity, byte[] Xml, List<string> Errors)> MonthAsync(TestDb t, int month)
    {
        var exporter = new SaftExporter(t.Db);
        var activity = await exporter.ActivityAsync(t.Company.Id, 2026, month);
        var xml = await new SaftExporter(t.Db).MonthlyAsync(t.Company.Id, 2026, month, new DateOnly(2026, 12, 19));
        return (activity, xml, SaftExporter.Validate(xml));
    }

    private static void AssertNotPadded(byte[] xml)
    {
        var doc = XDocument.Load(new MemoryStream(xml));
        // No invented transactions, invoices or payments.
        Assert.Empty(doc.Descendants(N + "Transaction"));
        Assert.Empty(doc.Descendants(N + "Invoice"));
        Assert.Empty(doc.Descendants(N + "Payment"));
        Assert.Equal("0", doc.Root!.Element(N + "GeneralLedgerEntries")!.Element(N + "NumberOfEntries")!.Value);
    }

    [Fact]
    public async Task Month_without_transactions_but_with_balances_needs_nra_clarification_and_keeps_the_balances()
    {
        await using var t = await ReadyCompanyAsync();
        SetOwnership(t.Company);
        await t.Db.SaveChangesAsync();
        await AddMonthAsync(t);
        var (activity, xml, errors) = await MonthAsync(t, 4);
        Assert.Equal(SaftMonthActivity.NoTransactionsWithBalances, activity);
        Assert.NotEmpty(errors);
        Assert.Equal(SaftFileStatus.NeedsNRAClarification, SaftOpenQuestions.Assess(activity, errors));
        AssertNotPadded(xml);
        // Opening and closing balances are still reported from the earlier month.
        var doc = XDocument.Load(new MemoryStream(xml));
        var a411 = doc.Descendants(N + "Account").Single(a => a.Element(N + "AccountID")!.Value == "411");
        Assert.Equal("80.90", a411.Element(N + "OpeningDebitBalance")!.Value);
        Assert.Equal("80.90", a411.Element(N + "ClosingDebitBalance")!.Value);
    }

    [Fact]
    public async Task Month_without_transactions_or_balances_in_an_active_year_needs_nra_clarification()
    {
        await using var t = await ReadyCompanyAsync();
        SetOwnership(t.Company);
        await t.Db.SaveChangesAsync();
        await AddMonthAsync(t);
        var (activity, xml, errors) = await MonthAsync(t, 2);
        Assert.Equal(SaftMonthActivity.NoTransactionsNoBalances, activity);
        Assert.Equal(SaftFileStatus.NeedsNRAClarification, SaftOpenQuestions.Assess(activity, errors));
        AssertNotPadded(xml);
    }

    [Fact]
    public async Task Company_without_activity_for_the_whole_period_is_not_treated_as_exempt()
    {
        await using var t = await ReadyCompanyAsync();
        SetOwnership(t.Company);
        await t.Db.SaveChangesAsync();
        var (activity, xml, errors) = await MonthAsync(t, 5);
        Assert.Equal(SaftMonthActivity.NoActivityWholePeriod, activity);
        Assert.Equal(SaftFileStatus.NeedsNRAClarification, SaftOpenQuestions.Assess(activity, errors));
        AssertNotPadded(xml);
        Assert.Contains("не се приема за освобождаване", SaftOpenQuestions.EmptyMonth.Behaviour);
        Assert.All(SaftOpenQuestions.All, q => Assert.Equal(AccAI.Core.RegulatoryQuestionStatus.NeedsNRAClarification, q.Status));
    }

    [Fact]
    public async Task Month_with_a_sale_but_no_payment_or_purchase_needs_nra_clarification_not_padding()
    {
        await using var t = await ReadyCompanyAsync();
        SetOwnership(t.Company);
        await t.Db.SaveChangesAsync();
        var customer = await t.AddContactAsync();
        var sale = new Document
        {
            CompanyId = t.Company.Id, Direction = DocumentDirection.Sale, Type = DocumentType.Invoice, IssueDate = Day, TaxEventDate = Day,
            ContactId = customer.Id,
            Lines = { new DocumentLine { Description = "Услуга", Quantity = 1, UnitPrice = 50m, VatRate = 20, AccountId = (await t.Acc("703")).Id } },
        };
        await t.Documents.SaveDraftAsync(sale);
        await t.Documents.PostAsync(sale.Id);
        var (activity, xml, errors) = await MonthAsync(t, 3);
        Assert.Equal(SaftMonthActivity.HasTransactions, activity);
        // The schema needs at least one Payment and one purchase Invoice; nothing is invented to satisfy it.
        Assert.Equal(errors.Count, SaftOpenQuestions.EmptySectionErrors(errors).Count);
        Assert.Contains(errors, e => e.Contains("'Payments'"));
        Assert.Equal(SaftFileStatus.NeedsNRAClarification, SaftOpenQuestions.Assess(activity, errors));
        var doc = XDocument.Load(new MemoryStream(xml));
        Assert.Empty(doc.Descendants(N + "Payment"));
        Assert.Single(doc.Descendants(N + "Invoice"));
        // A real data error is not hidden behind the clarification status.
        Assert.Equal(SaftFileStatus.Invalid, SaftOpenQuestions.Assess(activity, errors.Append("Ред 1: The 'IsPartOfGroup' element is invalid").ToList()));
    }

    /// <summary>A sale, a purchase and a payment in March 2026, so every list the schema requires has at least one entry.</summary>
    internal static async Task<Document> AddMonthAsync(TestDb t)
    {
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

        return sale;
    }

    /// <summary>Ownership data as an accountant would enter it for a company owned by a Bulgarian holding.</summary>
    internal static void SetOwnership(Company c)
    {
        c.SaftOwnershipCode = 3; // part of a local group
        c.SaftUltimateOwnerNameBg = "Холдинг АД";
        c.SaftUltimateOwnerUic = "831641791";
    }

    internal static async Task<TestDb> ReadyCompanyAsync()
    {
        var t = await TestDb.CreateAsync();
        t.Company.Manager = "Иван Петров";
        t.Company.City = "София";
        t.Company.Iban = "BG80BNBG96611020345678";
        await t.Db.SaveChangesAsync();
        return t;
    }

    [Fact]
    public async Task The_company_is_never_reported_as_its_own_group_parent()
    {
        await using var t = await ReadyCompanyAsync();
        // Nothing entered: the export stops instead of inventing ownership data.
        Assert.Contains(SaftExporter.MissingCompanyData(t.Company), m => m.Contains("IsPartOfGroup"));
        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => new SaftExporter(t.Db).MonthlyAsync(t.Company.Id, 2026, 3));
        Assert.Contains(ex.Errors, m => m.Contains("собственост"));

        SetOwnership(t.Company);
        await t.Db.SaveChangesAsync();
        await AddMonthAsync(t);
        var xml = await new SaftExporter(t.Db).MonthlyAsync(t.Company.Id, 2026, 3, new DateOnly(2026, 4, 5));
        var errs = SaftExporter.Validate(xml);
        Assert.True(errs.Count == 0, string.Join("\n", errs));
        var ownership = XDocument.Load(new MemoryStream(xml)).Descendants(N + "Ownership").Single();
        Assert.Equal("3", ownership.Element(N + "IsPartOfGroup")!.Value);
        Assert.Equal("Холдинг АД", ownership.Element(N + "UltimateOwnerNameCyrillicBG")!.Value);
        Assert.Equal("831641791", ownership.Element(N + "UltimateOwnerUICBG")!.Value);
        // One Bulgarian parent: the foreign elements get "00" (Приложение № 2, S.O.7).
        Assert.Equal("00", ownership.Element(N + "UltimateOwnerNameCyrillicForeign")!.Value);
        Assert.Equal("00", ownership.Element(N + "UltimateOwnerNameLatinForeign")!.Value);
        Assert.Equal("00", ownership.Element(N + "CountryForeign")!.Value);
        Assert.DoesNotContain(t.Company.Name, ownership.ToString());
        Assert.DoesNotContain(t.Company.Eik, ownership.ToString());
    }

    [Fact]
    public async Task Invalid_documents_are_rejected_by_the_schema()
    {
        await using var t = await ReadyCompanyAsync();
        SetOwnership(t.Company);
        await t.Db.SaveChangesAsync();
        // A month without any document cannot satisfy the schema (each list needs one entry); it is reported, never padded.
        Assert.NotEmpty(SaftExporter.Validate(await new SaftExporter(t.Db).MonthlyAsync(t.Company.Id, 2026, 2, new DateOnly(2026, 3, 5))));
        await AddMonthAsync(t);
        var xml = await new SaftExporter(t.Db).MonthlyAsync(t.Company.Id, 2026, 3, new DateOnly(2026, 4, 5));
        Assert.Empty(SaftExporter.Validate(xml));

        byte[] Changed(Action<XDocument> change)
        {
            var doc = XDocument.Load(new MemoryStream(xml));
            change(doc);
            var ms = new MemoryStream();
            doc.Save(ms);
            return ms.ToArray();
        }
        // A code outside 1–5.
        Assert.NotEmpty(SaftExporter.Validate(Changed(d => d.Descendants(N + "IsPartOfGroup").Single().Value = "9")));
        // A required element missing.
        Assert.NotEmpty(SaftExporter.Validate(Changed(d => d.Descendants(N + "SoftwareID").Single().Remove())));
        // A wrong date format.
        Assert.NotEmpty(SaftExporter.Validate(Changed(d => d.Descendants(N + "AuditFileDateCreated").Single().Value = "05.04.2026")));
        // Another namespace: not a NAP SAF-T file at all.
        Assert.NotEmpty(SaftExporter.Validate(System.Text.Encoding.UTF8.GetBytes(System.Text.Encoding.UTF8.GetString(xml).Replace(SaftExporter.Ns, "urn:other"))));
    }

    [Fact]
    public void File_names_carry_the_eik_and_period_in_ascii()
    {
        var c = new Company { Eik = "121684727", Name = "Тест ЕООД" };
        var name = SaftExporter.FileName(c, 2026, 3);
        Assert.Equal("SAFT_121684727_202603.xml", name);
        Assert.True(SaftExporter.IsValidFileName(name, c, 2026, 3));
        Assert.False(SaftExporter.IsValidFileName("SAFT_Тест_202603.xml", c, 2026, 3));
        Assert.False(SaftExporter.IsValidFileName("SAFT_121684727_202604.xml", c, 2026, 3));
        Assert.False(SaftExporter.IsValidFileName("SAFT_121684727_202603.txt", c, 2026, 3));
    }

    [Fact]
    public void Built_in_schema_is_identified_by_content_not_by_name_or_attribute()
    {
        var info = NapSchemaStore.Info();
        Assert.Equal("1.0.3", NapSchemaStore.ContentVersion(NapSchemaStore.SchemaBytes()));
        Assert.Equal("1.0.2", info.DeclaredVersion); // NAP's file still carries the old attribute
        Assert.Equal(NapSchemaStore.BuiltInSha256, info.Sha256);
        var root = XDocument.Load(new MemoryStream(NapSchemaStore.SchemaBytes())).Root!;
        Assert.Equal(SaftExporter.Ns, (string?)root.Attribute("targetNamespace"));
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
