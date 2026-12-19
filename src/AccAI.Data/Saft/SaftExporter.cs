using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Schema;
using AccAI.Core.Documents;
using AccAI.Core.Entities;
using AccAI.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Data.Saft;

/// <summary>
/// Monthly SAF-T file (стандартен одиторски файл) in NAP's Bulgarian format, schema v1.0.3:
/// chart of accounts with balances, customers, suppliers, tax and unit tables, products,
/// all journal entries of the month, sales and purchase invoices and payments.
/// </summary>
public class SaftExporter(AccAIDbContext db)
{
    public const string Ns = "mf:nra:dgti:dxxxx:declaration:v1";
    private const string NoParty = "0";
    private const string NoProduct = "0";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private XmlWriter _w = null!;
    private string _currency = "EUR";

    /// <summary>Company details the file needs; empty when everything is filled in.</summary>
    public static List<string> MissingCompanyData(Company c)
    {
        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(c.Iban)) missing.Add("IBAN на фирмата");
        if (string.IsNullOrWhiteSpace(c.City)) missing.Add("град");
        // МОЛ is no longer required: S.CI.1 ContactPerson is Optional from 1.0.3 (Приложение № 2, Hist, item 10).
        missing.AddRange(SaftOwnershipRules.Problems(c));
        return missing;
    }

    /// <summary>
    /// File name offered for download: ASCII only, with the ЕИК and the period, so files of different companies and months
    /// cannot be confused. NAP's portal accepts the XML itself; AccAI does not claim this is a NAP-mandated name.
    /// </summary>
    public static string FileName(Company c, int year, int month) => $"SAFT_{c.Eik}_{year:D4}{month:D2}.xml";

    /// <summary>Checks a SAF-T file name produced or chosen for a company and period.</summary>
    public static bool IsValidFileName(string name, Company c, int year, int month) =>
        name.Length <= 100 && name.All(ch => ch < 128 && (char.IsLetterOrDigit(ch) || ch is '_' or '-' or '.')) &&
        name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) && name.Contains(c.Eik) && name.Contains($"{year:D4}{month:D2}");

    /// <summary>Whether the month has journal entries, balances, or no activity in the whole fiscal year.</summary>
    public async Task<SaftMonthActivity> ActivityAsync(int companyId, int year, int month)
    {
        var start = new DateOnly(year, month, 1);
        var end = start.AddMonths(1).AddDays(-1);
        if (await db.JournalEntries.AnyAsync(e => e.CompanyId == companyId && e.Date >= start && e.Date <= end))
            return SaftMonthActivity.HasTransactions;
        // Balances: any account whose lines up to the end of the month do not net to zero.
        var balances = await (from l in db.JournalLines.AsNoTracking()
                              join e in db.JournalEntries on l.JournalEntryId equals e.Id
                              where e.CompanyId == companyId && e.Date <= end
                              select new { l.AccountId, l.Debit, l.Credit }).ToListAsync();
        if (balances.GroupBy(b => b.AccountId).Any(g => g.Sum(x => x.Debit) != g.Sum(x => x.Credit)))
            return SaftMonthActivity.NoTransactionsWithBalances;
        var yearStart = new DateOnly(year, 1, 1);
        var yearEnd = new DateOnly(year, 12, 31);
        return await db.JournalEntries.AnyAsync(e => e.CompanyId == companyId && e.Date >= yearStart && e.Date <= yearEnd)
            ? SaftMonthActivity.NoTransactionsNoBalances
            : SaftMonthActivity.NoActivityWholePeriod;
    }

    public async Task<byte[]> MonthlyAsync(int companyId, int year, int month, DateOnly? created = null)
    {
        var company = await db.Companies.AsNoTracking().SingleAsync(c => c.Id == companyId);
        var start = new DateOnly(year, month, 1);
        var end = start.AddMonths(1).AddDays(-1);
        _currency = string.IsNullOrWhiteSpace(company.BaseCurrency) ? "EUR" : company.BaseCurrency;

        var accounts = await db.Accounts.AsNoTracking().Where(a => a.CompanyId == companyId).ToListAsync();
        var lines = await (from l in db.JournalLines.AsNoTracking()
                           join e in db.JournalEntries on l.JournalEntryId equals e.Id
                           where e.CompanyId == companyId && e.Date <= end
                           select new LineRow(l.Id, e.Id, l.AccountId, l.ContactId, e.Date, l.Debit, l.Credit)).ToListAsync();
        var entries = await db.JournalEntries.AsNoTracking().Include(e => e.Lines)
            .Where(e => e.CompanyId == companyId && e.Date >= start && e.Date <= end).OrderBy(e => e.Number).ToListAsync();
        var contacts = await db.Contacts.AsNoTracking().Where(c => c.CompanyId == companyId).ToDictionaryAsync(c => c.Id);
        var docs = await db.Documents.AsNoTracking().Include(d => d.Lines).Include(d => d.Contact)
            .Where(d => d.CompanyId == companyId && d.Status != DocumentStatus.Draft && d.TaxEventDate >= start && d.TaxEventDate <= end)
            .OrderBy(d => d.IssueDate).ThenBy(d => d.Number).ToListAsync();
        var payments = await db.Payments.AsNoTracking().Include(p => p.MoneyAccount).Include(p => p.CounterAccount).Include(p => p.Contact)
            .Include(p => p.Allocations).ThenInclude(a => a.Document)
            .Where(p => p.CompanyId == companyId && p.Status == PaymentStatus.Posted && p.Date >= start && p.Date <= end)
            .OrderBy(p => p.Date).ThenBy(p => p.Id).ToListAsync();
        var items = await db.Items.AsNoTracking().Where(i => i.CompanyId == companyId).ToDictionaryAsync(i => i.Id);
        var byId = accounts.ToDictionary(a => a.Id);

        var ms = new MemoryStream();
        _w = XmlWriter.Create(ms, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true });
        _w.WriteStartDocument();
        _w.WriteStartElement("nsSAFT", "AuditFile", Ns);

        Header(company, year, month, created ?? DateOnly.FromDateTime(DateTime.Today));

        Open("MasterFilesMonthly");
        GeneralLedgerAccounts(accounts, lines, start);
        var customerAccount = accounts.FirstOrDefault(a => a.Code == "411");
        var supplierAccount = accounts.FirstOrDefault(a => a.Code == "401");
        Parties("Customers", "Customer", "CustomerID", customerAccount, contacts, lines, start,
            c => c.IsCustomer || docs.Any(d => d.ContactId == c.Id && d.Direction == DocumentDirection.Sale));
        Parties("Suppliers", "Supplier", "SupplierID", supplierAccount, contacts, lines, start,
            c => c.IsSupplier || docs.Any(d => d.ContactId == c.Id && d.Direction == DocumentDirection.Purchase));
        TaxTable(docs);
        UomTable(items.Values, docs);
        Products(items.Values, docs);
        Close();

        GeneralLedgerEntries(entries, byId, contacts, docs, year, month);

        Open("SourceDocumentsMonthly");
        Invoices("SalesInvoices", docs.Where(d => d.Direction == DocumentDirection.Sale).ToList(), items, byId, year, month);
        Payments(payments, year, month);
        Invoices("PurchaseInvoices", docs.Where(d => d.Direction == DocumentDirection.Purchase).ToList(), items, byId, year, month);
        Close();

        _w.WriteEndElement();
        _w.WriteEndDocument();
        _w.Flush();
        return ms.ToArray();
    }

    /// <summary>Validates a file for submission today. See <see cref="Validate(byte[], DateOnly)"/>.</summary>
    public static List<string> Validate(byte[] xml) => Validate(xml, DateOnly.FromDateTime(DateTime.Today));

    /// <summary>
    /// Validates a file against the schema version in force on the submission date (not the reporting period; a corrective
    /// file is checked against the schema current when it is submitted). Returns the problems found, or none. When AccAI has
    /// no official file for that version, this is reported as a problem instead of checking against another version.
    /// </summary>
    public static List<string> Validate(byte[] xml, DateOnly submissionDate)
    {
        var errors = new List<string>();
        var version = SaftSchemaVersions.For(submissionDate);
        var set = NapSchemaStore.SchemaSet(version.Version);
        if (set is null)
        {
            errors.Add($"За подаване на {submissionDate:dd.MM.yyyy} се изисква схема {version.Version}, а AccAI няма официалния файл за нея. " +
                       "Заредете официалната схема от сайта на НАП; файлът не е проверен спрямо друга версия.");
            return errors;
        }
        // Warnings are reported too: an element the schema does not know (e.g. a wrong namespace) is only a warning
        // for XmlReader, and such a file would otherwise pass as valid.
        var settings = new XmlReaderSettings
        {
            ValidationType = ValidationType.Schema, Schemas = set,
            ValidationFlags = XmlSchemaValidationFlags.ReportValidationWarnings | XmlSchemaValidationFlags.ProcessIdentityConstraints,
        };
        settings.ValidationEventHandler += (_, e) =>
        {
            if (errors.Count < 200) errors.Add($"Ред {e.Exception?.LineNumber}: {e.Message}");
        };
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(xml), settings);
            var rootChecked = false;
            while (reader.Read())
            {
                if (!rootChecked && reader.NodeType == XmlNodeType.Element)
                {
                    rootChecked = true;
                    if (reader.LocalName != "AuditFile" || reader.NamespaceURI != Ns)
                        errors.Add($"Основният елемент трябва да е AuditFile в пространството от имена {Ns}.");
                }
            }
        }
        catch (XmlException ex) { errors.Add($"Ред {ex.LineNumber}: невалиден XML – {ex.Message}"); }
        return errors;
    }

    private sealed record LineRow(int Id, int EntryId, int AccountId, int? ContactId, DateOnly Date, decimal Debit, decimal Credit);

    // Header

    private void Header(Company c, int year, int month, DateOnly created)
    {
        Open("Header");
        Text("AuditFileVersion", "007");
        Text("AuditFileCountry", "BG");
        Text("AuditFileDateCreated", Date(created));
        Text("SoftwareCompanyName", "AccAI");
        Text("SoftwareID", "AccAI");
        Text("SoftwareVersion", "1.0");

        Open("Company");
        Text("RegistrationNumber", Clip(c.Eik, 35, NoParty));
        Text("Name", Clip(c.Name, 70, "-"));
        Address("Address", c.Address, c.City, c.PostCode, "BG");
        Open("Contact");
        // S.CI.1 ContactPerson is Optional from 1.0.3; an optional element without data is not submitted
        // (Приложение № 3, Format Reporting 1.0.1), so it is written only when the МОЛ is known.
        if (!string.IsNullOrWhiteSpace(c.Manager))
        {
            Open("ContactPerson");
            var (first, last) = SplitName(c.Manager);
            Text("FirstName", first);
            Text("LastName", last);
            Close();
        }
        Close();
        Open("TaxRegistration");
        Text("TaxRegistrationNumber", Clip(c.Eik, 35, NoParty));
        Text("TaxType", c.IsVatRegistered ? "100010" : "100020");
        if (!string.IsNullOrWhiteSpace(c.VatNumber)) Text("TaxNumber", Clip(c.VatNumber, 35));
        Close();
        Open("BankAccount");
        Text("IBANNumber", Clip(c.Iban?.Replace(" ", ""), 35, "-"));
        Close();
        Close();

        // Ownership: only what the accountant entered for the company's real group structure. The company's own name
        // and ЕИК are never written as the ultimate parent: that would be a false statement without a legal basis.
        if (MissingCompanyData(c).Any(m => m.StartsWith("SAF-T")))
            throw new ValidationFailedException(new[] { "Попълнете данните за собственост и група за SAF-T в „Данни за фирмата“." });
        // Values and "00" placeholders follow Приложение № 2, rows S.O.1–S.O.11 (see SaftOwnershipRules).
        var o = SaftOwnershipRules.Values(c);
        Open("Ownership");
        Text("IsPartOfGroup", o.Code.ToString(Inv));
        Text("UltimateOwnerNameCyrillicBG", Clip(o.UltimateOwnerNameCyrillicBG, 70));
        Text("UltimateOwnerUICBG", Clip(o.UltimateOwnerUICBG, 35));
        Text("UltimateOwnerNameCyrillicForeign", Clip(o.UltimateOwnerNameCyrillicForeign, 70));
        Text("UltimateOwnerNameLatinForeign", Clip(o.UltimateOwnerNameLatinForeign, 70));
        Text("CountryForeign", o.CountryForeign);
        Close();

        Text("DefaultCurrencyCode", _currency);
        Open("SelectionCriteria");
        Text("TaxReportingJurisdiction", "NRA");
        Text("PeriodStart", month.ToString(Inv));
        Text("PeriodStartYear", year.ToString(Inv));
        Text("PeriodEnd", month.ToString(Inv));
        Text("PeriodEndYear", year.ToString(Inv));
        Close();
        Text("HeaderComment", "M");
        Text("TaxAccountingBasis", "A");
        Close();
    }

    // Master files

    private void GeneralLedgerAccounts(List<Account> accounts, List<LineRow> lines, DateOnly start)
    {
        var totals = lines.GroupBy(l => l.AccountId).ToDictionary(g => g.Key, g =>
            (Opening: g.Where(l => l.Date < start).Sum(l => l.Debit - l.Credit), Closing: g.Sum(l => l.Debit - l.Credit)));
        Open("GeneralLedgerAccounts");
        foreach (var a in accounts.Where(a => a.AllowPosting && (a.IsActive || totals.ContainsKey(a.Id))).OrderBy(a => a.Code, StringComparer.Ordinal))
        {
            var t = totals.GetValueOrDefault(a.Id);
            Open("Account");
            Text("AccountID", NapAccount(a.Code));
            Text("AccountDescription", Clip(a.Name, 256, a.Code));
            Text("TaxpayerAccountID", Clip(a.Code, 70));
            Text("AccountType", a.Type switch { AccountType.Active => "Active", AccountType.Passive => "Passive", _ => "Bifunctional" });
            Balance("OpeningDebitBalance", "OpeningCreditBalance", t.Opening);
            Balance("ClosingDebitBalance", "ClosingCreditBalance", t.Closing);
            Close();
        }
        Close();
    }

    private void Parties(string list, string tag, string idTag, Account? account, Dictionary<int, Contact> contacts,
        List<LineRow> lines, DateOnly start, Func<Contact, bool> include)
    {
        var onAccount = account is null ? new Dictionary<int, (decimal, decimal)>() :
            lines.Where(l => l.AccountId == account.Id && l.ContactId != null).GroupBy(l => l.ContactId!.Value)
                .ToDictionary(g => g.Key, g => (g.Where(l => l.Date < start).Sum(l => l.Debit - l.Credit), g.Sum(l => l.Debit - l.Credit)));
        Open(list);
        foreach (var c in contacts.Values.Where(c => include(c) || onAccount.ContainsKey(c.Id)).OrderBy(c => c.Name))
        {
            var (opening, closing) = onAccount.GetValueOrDefault(c.Id);
            Open(tag);
            Open("CompanyStructure");
            Text("RegistrationNumber", PartyId(c));
            Text(IsCyrillic(c.Name) ? "Name" : "NameLatin", Clip(c.Name, 70, "-"));
            Address("Address", c.Address, c.City, null, Country(c.Country));
            if (!string.IsNullOrWhiteSpace(c.VatNumber))
            {
                Open("TaxRegistration");
                Text("TaxRegistrationNumber", Clip(c.VatNumber, 35));
                Text("TaxType", "100010");
                Close();
            }
            if (!string.IsNullOrWhiteSpace(c.Iban))
            {
                Open("BankAccount");
                Text("IBANNumber", Clip(c.Iban, 35));
                Close();
            }
            Text("RelatedParty", "N");
            Close();
            Text(idTag, PartyId(c));
            Text("AccountID", account is null ? (tag == "Customer" ? "411" : "401") : NapAccount(account.Code));
            Balance("OpeningDebitBalance", "OpeningCreditBalance", opening);
            Balance("ClosingDebitBalance", "ClosingCreditBalance", closing);
            Close();
        }
        Close();
    }

    private void TaxTable(List<Document> docs)
    {
        var used = docs.SelectMany(d => d.Lines.Select(l => VatCode(d, l.VatRate))).Append("100211").Distinct().OrderBy(x => x).ToList();
        Open("TaxTable");
        Open("TaxTableEntry");
        Text("TaxType", "100");
        Text("Description", "Данък върху добавената стойност");
        foreach (var code in used)
        {
            Open("TaxCodeDetails");
            Text("TaxCode", code);
            Text("Description", VatCodeNames.GetValueOrDefault(code, code));
            Text("TaxPercentage", Money(VatCodeRates.GetValueOrDefault(code)));
            Text("Country", "BG");
            Close();
        }
        Close();
        Open("TaxTableEntry");
        Text("TaxType", "000");
        Text("Description", "Неприложимо");
        Open("TaxCodeDetails");
        Text("TaxCode", "000000");
        Text("Description", "Неприложим код");
        Text("TaxPercentage", "0.00");
        Text("Country", "BG");
        Close();
        Close();
        Close();
    }

    private void UomTable(IEnumerable<Item> items, List<Document> docs)
    {
        var units = items.Select(i => i.Unit).Concat(docs.SelectMany(d => d.Lines.Select(l => l.Unit)))
            .Select(UnitCode).Append("H87").Distinct().OrderBy(x => x).ToList();
        Open("UOMTable");
        foreach (var u in units)
        {
            Open("UOMTableEntry");
            Text("UnitOfMeasure", u);
            Text("Description", UnitNames.GetValueOrDefault(u, u));
            Close();
        }
        Close();
    }

    private void Products(IEnumerable<Item> items, List<Document> docs)
    {
        Open("Products");
        // Lines typed without a catalogue item are reported under the generic product code 0.
        Product(NoProduct, "Стоки и услуги без код", "H87");
        foreach (var i in items.OrderBy(i => i.Code)) Product(ProductCode(i), Clip(i.Name, 256, i.Code), UnitCode(i.Unit));
        Close();
    }

    private void Product(string code, string description, string unit)
    {
        Open("Product");
        Text("ProductCode", code);
        Text("Description", description);
        Text("ProductCommodityCode", "0");
        Text("UOMBase", unit);
        Text("UOMStandard", unit);
        Text("UOMToUOMBaseConversionFactor", "1");
        Close();
    }

    // General ledger

    private void GeneralLedgerEntries(List<JournalEntry> entries, Dictionary<int, Account> accounts, Dictionary<int, Contact> contacts,
        List<Document> docs, int year, int month)
    {
        var docById = docs.ToDictionary(d => d.Id);
        Open("GeneralLedgerEntries");
        Text("NumberOfEntries", entries.Count.ToString(Inv));
        Text("TotalDebit", Money(entries.Sum(e => e.TotalDebit)));
        Text("TotalCredit", Money(entries.Sum(e => e.TotalCredit)));
        if (entries.Count > 0)
        {
            Open("Journal");
            Text("JournalID", "GL");
            Text("Description", "Главна книга");
            Text("Type", "GL");
            foreach (var e in entries)
            {
                var doc = e.DocumentId is { } did ? docById.GetValueOrDefault(did) : null;
                string Customer(JournalLine l) => l.ContactId is { } id && accounts[l.AccountId].Code.StartsWith("41") ? PartyId(contacts[id]) : NoParty;
                string Supplier(JournalLine l) => l.ContactId is { } id && accounts[l.AccountId].Code.StartsWith("40") ? PartyId(contacts[id]) : NoParty;
                var desc = Clip(e.Description, 256, "Счетоводна статия");

                Open("Transaction");
                Text("TransactionID", TransactionId(e));
                Text("Period", month.ToString(Inv));
                Text("PeriodYear", year.ToString(Inv));
                Text("TransactionDate", Date(e.Date));
                Text("TransactionType", e.ReversesEntryId != null ? "Reversal" : "Normal");
                Text("Description", desc);
                Text("SystemEntryDate", Date(DateOnly.FromDateTime(e.CreatedAtUtc == default ? e.Date.ToDateTime(TimeOnly.MinValue) : e.CreatedAtUtc)));
                Text("GLPostingDate", Date(e.Date));
                Text("CustomerID", e.Lines.Select(Customer).FirstOrDefault(x => x != NoParty) ?? NoParty);
                Text("SupplierID", e.Lines.Select(Supplier).FirstOrDefault(x => x != NoParty) ?? NoParty);
                foreach (var l in e.Lines)
                {
                    var account = accounts[l.AccountId];
                    Open("TransactionLine");
                    Text("RecordID", l.Id.ToString(Inv));
                    Text("AccountID", NapAccount(account.Code));
                    Text("TaxpayerAccountID", Clip(account.Code, 70));
                    if (doc is not null) Text("SourceDocumentID", Clip(doc.Number, 35, doc.Id.ToString(Inv)));
                    Text("CustomerID", Customer(l));
                    Text("SupplierID", Supplier(l));
                    Text("Description", Clip(l.Note, 256, desc));
                    Amount(l.Debit != 0 ? "DebitAmount" : "CreditAmount", l.Debit != 0 ? l.Debit : l.Credit);
                    var isVat = account.Code.StartsWith("453") && doc is not null;
                    var rate = isVat ? doc!.Lines.Where(x => x.VatRate > 0).Select(x => x.VatRate).DefaultIfEmpty(0).Max() : 0;
                    TaxInformation(isVat ? "100" : "000", isVat ? VatCode(doc!, rate) : "000000", isVat ? rate : 0, null,
                        isVat ? (l.Debit != 0 ? l.Debit : l.Credit) : 0);
                    Close();
                }
                Close();
            }
            Close();
        }
        Close();
    }

    // Source documents

    private void Invoices(string list, List<Document> docs, Dictionary<int, Item> items, Dictionary<int, Account> accounts, int year, int month)
    {
        var sale = list == "SalesInvoices";
        Open(list);
        Text("NumberOfEntries", docs.Count.ToString(Inv));
        // Sales: credit notes are debits, other documents credits; purchases the other way round.
        decimal Net(Document d) => d.NetAmount;
        Text("TotalDebit", Money(docs.Where(d => (d.Type == DocumentType.CreditNote) == sale).Sum(Net)));
        Text("TotalCredit", Money(docs.Where(d => (d.Type == DocumentType.CreditNote) != sale).Sum(Net)));
        foreach (var d in docs)
        {
            var c = d.Contact!;
            Open("Invoice");
            Text("InvoiceNo", Clip(d.Number, 70, d.Id.ToString(Inv)));
            Open(sale ? "CustomerInfo" : "SupplierInfo");
            Text(sale ? "CustomerID" : "SupplierID", PartyId(c));
            Text("Name", Clip(c.Name, 70, "-"));
            Address("BillingAddress", c.Address, c.City, null, Country(c.Country));
            Close();
            Text("AccountID", sale ? "411" : "401");
            Text("Period", month.ToString(Inv));
            Text("PeriodYear", year.ToString(Inv));
            Text("InvoiceDate", Date(d.IssueDate));
            Text("InvoiceType", Core.Vat.VatLedgerBuilder.DocTypeCode(d.Type));
            Text("SelfBillingIndicator", "N");
            Text("TransactionID", d.JournalEntryId?.ToString(Inv) ?? "0");
            int n = 0;
            foreach (var l in d.Lines)
            {
                var net = DocumentCalculator.LineNet(l);
                var item = l.ItemId is { } iid ? items.GetValueOrDefault(iid) : null;
                Open("InvoiceLine");
                Text("LineNumber", (++n).ToString(Inv));
                Text("AccountID", accounts.TryGetValue(l.AccountId, out var acc) ? NapAccount(acc.Code) : "100");
                Text("ProductCode", item is null ? NoProduct : ProductCode(item));
                Text("ProductDescription", Clip(l.Description, 256, "-"));
                Text("Quantity", l.Quantity.ToString("0.######", Inv));
                Text("InvoiceUOM", UnitCode(l.Unit));
                Text("UOMToUOMBaseConversionFactor", "1");
                Text("UnitPrice", Money(l.UnitPrice));
                Text("TaxPointDate", Date(d.TaxEventDate));
                if (d.Type == DocumentType.CreditNote)
                {
                    Open("References");
                    Open("CreditNote");
                    Text("Reference", Clip(d.RelatedDocumentId?.ToString(Inv), 35, "-"));
                    Close();
                    Close();
                }
                Text("Description", Clip(l.Description, 256, "-"));
                Amount("InvoiceLineAmount", net);
                Text("DebitCreditIndicator", (d.Type == DocumentType.CreditNote) == sale ? "D" : "C");
                TaxInformation("100", VatCode(d, l.VatRate), l.VatRate, net, DocumentCalculator.Round(net * l.VatRate / 100m), d.VatExemptionReason);
                Close();
            }
            Open("InvoiceDocumentTotals");
            foreach (var b in DocumentCalculator.Breakdown(d))
                TaxInformation("100", VatCode(d, b.Rate), b.Rate, b.NetAmount, b.VatAmount, null, "TaxInformationTotals");
            Text("NetTotal", Money(d.NetAmount));
            Text("GrossTotal", Money(d.NetAmount + d.VatAmount));
            Close();
            Close();
        }
        Close();
    }

    private void Payments(List<Payment> payments, int year, int month)
    {
        Open("Payments");
        Text("NumberOfEntries", payments.Count.ToString(Inv));
        Text("TotalDebit", Money(payments.Where(p => p.Direction == PaymentDirection.Receipt).Sum(p => p.Amount)));
        Text("TotalCredit", Money(payments.Where(p => p.Direction != PaymentDirection.Receipt).Sum(p => p.Amount)));
        foreach (var p in payments)
        {
            var receipt = p.Direction == PaymentDirection.Receipt;
            var party = p.Contact is null ? NoParty : PartyId(p.Contact);
            var cash = p.MoneyAccount?.Code.StartsWith("50") == true && p.MoneyAccount.Code[..3] is "501" or "502";
            var desc = Clip(p.Description, 256, receipt ? "Получено плащане" : "Извършено плащане");
            Open("Payment");
            Text("PaymentRefNo", Clip(p.Number, 35, p.Id.ToString(Inv)));
            Text("Period", month.ToString(Inv));
            Text("PeriodYear", year.ToString(Inv));
            Text("TransactionID", p.JournalEntryId?.ToString(Inv) ?? "0");
            Text("TransactionDate", Date(p.Date));
            // NAP payment method codes: 01 cash, 03 bank transfer.
            Text("PaymentMethod", cash ? "01" : "03");
            Text("Description", desc);
            Open("PaymentLine");
            Text("LineNumber", "1");
            if (p.Allocations.FirstOrDefault()?.Document is { } doc) Text("SourceDocumentID", Clip(doc.Number, 35, doc.Id.ToString(Inv)));
            Text("AccountID", p.CounterAccount is null ? "100" : NapAccount(p.CounterAccount.Code));
            Text("CustomerID", receipt ? party : NoParty);
            Text("SupplierID", receipt ? NoParty : party);
            Text("TaxPointDate", Date(p.Date));
            Text("Description", desc);
            Text("DebitCreditIndicator", receipt ? "D" : "C");
            Amount("PaymentLineAmount", p.Amount);
            Close();
            Open("PaymentDocumentTotals");
            Text("NetTotal", Money(p.Amount));
            Text("GrossTotal", Money(p.Amount));
            Close();
            Close();
        }
        Close();
    }

    // Codes

    /// <summary>NAP's VAT codes (TAX-IMP, Приложение № 2) by ledger column.</summary>
    public static string VatCode(Document d, decimal rate)
    {
        if (d.Direction == DocumentDirection.Sale)
            return d.VatTreatment switch
            {
                VatTreatment.Export => "100214",
                VatTreatment.IntraEuSupply => "100215",
                VatTreatment.Article140 => "100216",
                VatTreatment.EuServices => "100217",
                VatTreatment.DistanceSales => "100218",
                VatTreatment.Exempt => "100219",
                VatTreatment.TriangularSupply => "100225",
                _ => rate == 20 ? "100211" : rate == 9 ? "100213" : "100219",
            };
        return d.VatTreatment switch
        {
            VatTreatment.NoCredit => "100330",
            VatTreatment.PartialCredit => "100332",
            VatTreatment.TriangularAcquisition => "100344",
            _ => rate > 0 ? "100331" : "100330",
        };
    }

    private static readonly Dictionary<string, string> VatCodeNames = new()
    {
        ["100211"] = "Данъчна основа на облагаемите доставки със ставка 20 %",
        ["100213"] = "ДО на облагаемите доставки със ставка 9 %",
        ["100214"] = "ДО на доставките със ставка 0 % по глава трета от ЗДДС",
        ["100215"] = "ДО на ВОД на стоки",
        ["100216"] = "Доставки по чл. 140, 146, 173, ал. 1 и 4 от ЗДДС",
        ["100217"] = "Данъчна основа на доставки на услуги по чл. 21, ал. 2 ЗДДС",
        ["100218"] = "Данъчна основа на доставки по чл. 69, ал. 2 ЗДДС",
        ["100219"] = "ДО на освободени доставки и освободените ВОП",
        ["100225"] = "ДО на доставки като посредник в тристранни операции",
        ["100330"] = "Получени доставки без право на данъчен кредит или без данък",
        ["100331"] = "Получени доставки с право на пълен данъчен кредит",
        ["100332"] = "Получени доставки с право на частичен данъчен кредит",
        ["100344"] = "ДО при придобиване на стоки от посредник в тристранна операция",
    };

    private static readonly Dictionary<string, decimal> VatCodeRates = new() { ["100211"] = 20m, ["100213"] = 9m };

    /// <summary>Unit codes from NAP's Unit_Of_Measure list (UN/ECE Rec. 20).</summary>
    public static string UnitCode(string? unit)
    {
        var u = (unit ?? "").Trim().ToLowerInvariant().TrimEnd('.');
        return u switch
        {
            "кг" or "kg" => "KGM",
            "г" or "гр" or "g" => "GRM",
            "т" or "тон" => "TNE",
            "м" or "m" => "MTR",
            "км" => "KMT",
            "м2" or "кв.м" or "кв. м" => "MTK",
            "м3" or "куб.м" or "куб. м" => "MTQ",
            "л" or "l" => "LTR",
            "ч" or "час" or "часа" => "HUR",
            "ден" or "дни" => "DAY",
            "мес" or "месец" => "MON",
            "к-т" or "комплект" => "SET",
            "чифт" => "PR",
            "пакет" or "пак" => "XPK",
            "услуга" or "усл" => "C62",
            _ => "H87", // бройка
        };
    }

    private static readonly Dictionary<string, string> UnitNames = new()
    {
        ["H87"] = "бройка", ["C62"] = "единица", ["KGM"] = "килограм", ["GRM"] = "грам", ["TNE"] = "тон", ["MTR"] = "метър",
        ["KMT"] = "километър", ["MTK"] = "квадратен метър", ["MTQ"] = "кубичен метър", ["LTR"] = "литър", ["HUR"] = "час",
        ["DAY"] = "ден", ["MON"] = "месец", ["SET"] = "набор", ["PR"] = "двойка", ["XPK"] = "пакет",
    };

    /// <summary>NAP account ids are 3 to 5 digits from the national chart; analytical codes are cut to that.</summary>
    public static string NapAccount(string code)
    {
        var digits = new string(code.TakeWhile(char.IsDigit).ToArray());
        if (digits.Length > 5) digits = digits[..5];
        return digits.Length >= 3 && digits[0] != '0' ? digits : "100";
    }

    private static string PartyId(Contact c)
    {
        var eik = (c.Eik ?? "").Trim();
        if (eik != "" && !c.IsPerson) return Clip(eik, 35);
        var vat = (c.VatNumber ?? "").Trim();
        return vat != "" ? Clip(vat, 35) : $"C{c.Id}";
    }

    private static string ProductCode(Item i) => Clip(i.Code, 70, $"P{i.Id}");

    private static string TransactionId(JournalEntry e) => $"{e.Date.Year}-{e.Number}";

    // XML helpers

    private void Open(string name) => _w.WriteStartElement("nsSAFT", name, Ns);
    private void Close() => _w.WriteEndElement();
    private void Text(string name, string value) => _w.WriteElementString("nsSAFT", name, Ns, value);

    private void Address(string tag, string? street, string? city, string? postCode, string country)
    {
        Open(tag);
        if (!string.IsNullOrWhiteSpace(street)) Text("StreetName", Clip(street, 70));
        Text("City", Clip(city, 35, "-"));
        if (!string.IsNullOrWhiteSpace(postCode)) Text("PostalCode", Clip(postCode, 18));
        Text("Country", country);
        Close();
    }

    private void Amount(string tag, decimal amount)
    {
        Open(tag);
        Text("Amount", Money(amount));
        Text("CurrencyCode", _currency);
        Text("CurrencyAmount", Money(amount));
        Close();
    }

    private void Balance(string debitTag, string creditTag, decimal balance) =>
        Text(balance >= 0 ? debitTag : creditTag, Money(Math.Abs(balance)));

    private void TaxInformation(string type, string code, decimal rate, decimal? baseAmount, decimal tax, string? exemption = null,
        string tag = "TaxInformation")
    {
        Open(tag);
        Text("TaxType", type);
        Text("TaxCode", code);
        Text("TaxPercentage", Money(rate));
        if (baseAmount is { } b) Text("TaxBase", Money(b));
        Amount("TaxAmount", tax);
        if (!string.IsNullOrWhiteSpace(exemption) && rate == 0) Text("TaxExemptionReason", Clip(exemption, 70));
        Close();
    }

    private static string Money(decimal v) => decimal.Round(v, 2, MidpointRounding.AwayFromZero).ToString("0.00", Inv);
    private static string Date(DateOnly d) => d.ToString("yyyy-MM-dd", Inv);

    private static string Clip(string? s, int max, string fallback = "")
    {
        var t = (s ?? "").Trim();
        if (t == "") return fallback;
        return t.Length <= max ? t : t[..max];
    }

    private static string Country(string? c) => string.IsNullOrWhiteSpace(c) || c.Trim().Length != 2 ? "BG" : c.Trim().ToUpperInvariant();
    private static bool IsCyrillic(string? s) => (s ?? "").Any(ch => ch is >= 'Ѐ' and <= 'ӿ');

    private static (string First, string Last) SplitName(string? name)
    {
        var parts = (name ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return ("-", "-");
        return (Clip(parts[0], 35), parts.Length == 1 ? Clip(parts[0], 70) : Clip(string.Join(" ", parts[1..]), 70));
    }
}
