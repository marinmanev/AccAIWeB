using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;
using AccAI.Core;
using AccAI.Core.Entities;
using AccAI.Data.Saft;

namespace AccAI.Tests;

/// <summary>
/// SAF-T schema 1.0.3 (NRA order З-ЦУ-30-1797/13.10.2026, from 01.11.2026): the version is picked by submission date, and
/// each element the user listed as changed is checked against the schema itself.
/// </summary>
public class SaftSchema103Tests
{
    private static readonly XNamespace N = SaftExporter.Ns;
    private static readonly DateOnly Before = new(2026, 10, 31), From = new(2026, 11, 1);

    private static XmlSchemaSet Schema103()
    {
        var set = NapSchemaStore.SchemaSet("1.0.3")!;
        set.Compile();
        return set;
    }

    private static List<string> ValidateAssets(XElement assets)
    {
        var errors = new List<string>();
        new XDocument(assets).Validate(Schema103(), (_, e) => errors.Add(e.Message));
        return errors;
    }

    private static List<string> ValidateAs(string globalType, XElement element)
    {
        var set = Schema103();
        var type = (XmlSchemaType)set.GlobalTypes[new XmlQualifiedName(globalType, SaftExporter.Ns)]!;
        var errors = new List<string>();
        new XDocument(element).Root!.Validate(type, set, (_, e) => errors.Add(e.Message));
        return errors;
    }

    private static XElement E(string name, params object?[] content) => new(N + name, content);

    /// <summary>One fixed asset in the "Assets" master file, with depreciation details unless a replacement is given.</summary>
    private static XElement Asset(bool startUpDate = true, object? valuation = null, string category = "4", string months = "12")
    {
        var address = E("PostalAddress", E("City", "София"), E("Country", "BG"));
        valuation ??= E("Valuations",
            E("ValuationSAP", E("ValuationClass", "1"), E("AcquisitionAndProductionCostsBegin", "0.00"), E("AcquisitionAndProductionCostsEnd", "1200.00"),
                E("InvestmentSupport", "0.00"), E("AssetLifeYear", "4"), E("AssetAddition", "1200.00"), E("Transfers", "0.00"), E("AssetDisposal", "0.00"),
                E("BookValueBegin", "0.00"), E("DepreciationMethod", "1"), E("DepreciationPercentage", "25"), E("DepreciationForPeriod", "300.00"),
                E("AppreciationForPeriod", "0.00"),
                E("ExtraordinaryDepreciationsForPeriod", E("ExtraordinaryDepreciationForPeriod", E("ExtraordinaryDepreciationMethod", "0"), E("ExtraordinaryDepreciationAmountForPeriod", "0.00"))),
                E("AccumulatedDepreciation", "300.00"), E("BookValueEnd", "900.00")),
            E("ValuationDAP", E("ValuationClass", "1"), E("CategoryTaxDepreciable", category), E("TaxDepreciableValue", "1200.00"),
                E("AccruedTaxDepreciation", "0.00"), E("TaxValueAsset", "1200.00"), E("AnnualTaxDepreciationRate", "50"), E("MonthChangeAssetValue", "0"),
                E("MonthSuspensionResumptionAccrual", "0"), E("MonthWriteOffAccounting", "0"), E("MonthWriteOffTax", "0"),
                E("NumberMonthsDepreciationDuring", months), E("DepreciationForPeriod", "600.00"), E("AccumulatedDepreciation", "600.00"),
                E("TaxValueEndPeriod", "600.00")));
        return E("Assets", E("Asset",
            E("AssetID", "ДМА-1"), E("AccountID", "204"), E("Description", "Компютър"),
            E("AssetSupplier", E("SupplierName", "Доставчик ООД"), E("SupplierID", "200000002"), address),
            E("DateOfAcquisition", "2026-01-15"),
            startUpDate ? E("StartUpDate", "2026-02-01") : null,
            valuation));
    }

    private static XElement NonDepreciable() => E("NonDepreciableAssetDetails",
        E("NDAAcquisitionAndProductionCostsBegin", "5000.00"), E("NDAAcquisitionAndProductionCostsEnd", "5000.00"), E("NDAInvestmentSupport", "0.00"),
        E("NDABookValueBegin", "5000.00"), E("RevaluationForPeriod", "0.00"), E("NDABookValueEnd", "5000.00"));

    [Fact]
    public void Schema_version_is_chosen_by_submission_date()
    {
        Assert.Equal("1.0.2", SaftSchemaVersions.For(Before).Version);
        Assert.Equal("1.0.2", SaftSchemaVersions.For(new DateOnly(2026, 4, 1)).Version);
        Assert.Equal("1.0.1", SaftSchemaVersions.For(new DateOnly(2026, 3, 31)).Version);
        Assert.Contains("З-ЦУ-30-359/27.02.2026", SaftSchemaVersions.For(Before).LegalBasis);
        Assert.Equal("1.0.3", SaftSchemaVersions.For(From).Version);
        Assert.Equal("1.0.3", SaftSchemaVersions.For(new DateOnly(2027, 6, 30)).Version);
        var v103 = SaftSchemaVersions.For(From);
        Assert.Contains("З-ЦУ-30-1797/13.10.2026", v103.LegalBasis);
        Assert.True(v103.ValidFromConfirmed);
        Assert.True(SaftSchemaVersions.For(Before).ValidFromConfirmed);
        // The start of 1.0.1 is not in the orders and is left open rather than guessed.
        Assert.Null(SaftSchemaVersions.For(new DateOnly(2026, 1, 15)).ValidFrom);
        Assert.False(SaftSchemaVersions.For(new DateOnly(2026, 1, 15)).ValidFromConfirmed);
        Assert.Equal("1.0.1", SaftSchemaVersions.FormatReportingVersion);
        // AccAI ships the 1.0.3 content only; there is no built-in 1.0.2 to fall back on.
        Assert.NotNull(NapSchemaStore.SchemaBytes("1.0.3"));
        Assert.Null(NapSchemaStore.SchemaBytes("1.0.2"));
        Assert.Null(NapSchemaStore.SchemaBytes("1.0.1"));
    }

    [Fact]
    public async Task A_corrective_file_for_an_earlier_period_is_checked_against_the_schema_on_the_submission_date()
    {
        await using var t = await SaftTests.ReadyCompanyAsync();
        SaftTests.SetOwnership(t.Company);
        await t.Db.SaveChangesAsync();
        await SaftTests.AddMonthAsync(t);
        // March 2026 data (reporting period under 1.0.2), corrected and submitted in December 2026.
        var xml = await new SaftExporter(t.Db).MonthlyAsync(t.Company.Id, 2026, 3, new DateOnly(2026, 12, 19));
        var errors = SaftExporter.Validate(xml, new DateOnly(2026, 12, 19));
        Assert.True(errors.Count == 0, string.Join("\n", errors));
        // Submitted before 01.11.2026, 1.0.2 applies; without its official file the check refuses instead of using 1.0.3.
        var old = SaftExporter.Validate(xml, Before);
        Assert.Single(old);
        Assert.Contains("1.0.2", old[0]);
    }

    [Fact]
    public void Asset_with_depreciation_details_is_valid_and_StartUpDate_is_optional()
    {
        Assert.Empty(ValidateAssets(Asset()));
        Assert.Empty(ValidateAssets(Asset(startUpDate: false)));
    }

    [Fact]
    public void NonDepreciableAssetDetails_replaces_the_depreciation_details()
    {
        Assert.Empty(ValidateAssets(Asset(valuation: NonDepreciable())));
        // It is a choice: both together, or neither, is invalid.
        var both = Asset();
        both.Element(N + "Asset")!.Add(NonDepreciable());
        Assert.NotEmpty(ValidateAssets(both));
        var neither = Asset();
        neither.Element(N + "Asset")!.Element(N + "Valuations")!.Remove();
        Assert.NotEmpty(ValidateAssets(neither));
        // All six amounts are required.
        var partial = NonDepreciable();
        partial.Element(N + "RevaluationForPeriod")!.Remove();
        Assert.NotEmpty(ValidateAssets(Asset(valuation: partial)));
    }

    [Theory]
    [InlineData("0", true)]
    [InlineData("1", true)]
    [InlineData("7", true)]
    [InlineData("-1", false)]
    [InlineData("8", false)]
    [InlineData("3.5", false)]
    [InlineData("A", false)]
    public void CategoryTaxDepreciable_accepts_only_0_to_7(string value, bool valid) =>
        Assert.Equal(valid, ValidateAssets(Asset(category: value)).Count == 0);

    [Theory]
    [InlineData("0", true)]
    [InlineData("12", true)]
    [InlineData("-1", false)]
    [InlineData("1.5", false)]
    [InlineData("дванадесет", false)]
    public void NumberMonthsDepreciationDuring_is_a_non_negative_whole_number(string value, bool valid) =>
        Assert.Equal(valid, ValidateAssets(Asset(months: value)).Count == 0);

    [Fact]
    public void ContactPerson_is_optional_and_OtherTitles_may_repeat()
    {
        Assert.Empty(ValidateAs("ContactInformationStructure", E("Contact", E("Telephone", "0888000000"))));
        Assert.Empty(ValidateAs("ContactInformationStructure", E("Contact")));
        var person = E("ContactPerson", E("FirstName", "Иван"), E("LastName", "Петров"));
        Assert.Empty(ValidateAs("PersonNameStructure", person));
        person.Add(E("OtherTitles", "д-р"), E("OtherTitles", "инж."));
        Assert.Empty(ValidateAs("PersonNameStructure", person));
        // The name itself is still required.
        Assert.NotEmpty(ValidateAs("PersonNameStructure", E("ContactPerson", E("FirstName", "Иван"))));
    }

    [Fact]
    public async Task Header_contact_without_ContactPerson_is_valid_in_a_full_file()
    {
        await using var t = await SaftTests.ReadyCompanyAsync();
        SaftTests.SetOwnership(t.Company);
        await t.Db.SaveChangesAsync();
        await SaftTests.AddMonthAsync(t);
        var doc = XDocument.Load(new MemoryStream(await new SaftExporter(t.Db).MonthlyAsync(t.Company.Id, 2026, 3, new DateOnly(2026, 12, 19))));
        var person = doc.Root!.Element(N + "Header")!.Descendants(N + "ContactPerson").Single();
        person.Add(new XElement(N + "OtherTitles", "д-р"), new XElement(N + "OtherTitles", "проф."));
        Assert.Empty(SaftExporter.Validate(Save(doc), From));
        person.Remove();
        Assert.Empty(SaftExporter.Validate(Save(doc), From));
    }

    [Fact]
    public async Task InvoiceSettlement_may_appear_more_than_once_in_an_invoice()
    {
        await using var t = await SaftTests.ReadyCompanyAsync();
        SaftTests.SetOwnership(t.Company);
        await t.Db.SaveChangesAsync();
        await SaftTests.AddMonthAsync(t);
        var doc = XDocument.Load(new MemoryStream(await new SaftExporter(t.Db).MonthlyAsync(t.Company.Id, 2026, 3, new DateOnly(2026, 12, 19))));
        var invoice = doc.Descendants(N + "SalesInvoices").Single().Element(N + "Invoice")!;
        XElement Settlement(string amount, string date) => new(N + "InvoiceSettlement",
            new XElement(N + "SettlementAmount", new XElement(N + "Amount", amount),
                new XElement(N + "CurrencyCode", "EUR"), new XElement(N + "CurrencyAmount", amount)), new XElement(N + "SettlementDate", date));
        invoice.Elements(N + "InvoiceLine").Last().AddAfterSelf(Settlement("50.00", "2026-03-13"), Settlement("30.00", "2026-04-02"), Settlement("50.90", "2026-05-10"));
        var errors = SaftExporter.Validate(Save(doc), From);
        Assert.True(errors.Count == 0, string.Join("\n", errors));
        Assert.Equal(3, invoice.Elements(N + "InvoiceSettlement").Count());
        // SettlementAmount is required inside each one.
        invoice.Elements(N + "InvoiceSettlement").First().Element(N + "SettlementAmount")!.Remove();
        Assert.NotEmpty(SaftExporter.Validate(Save(doc), From));
    }

    private static byte[] Save(XDocument doc)
    {
        var ms = new MemoryStream();
        doc.Save(ms);
        return ms.ToArray();
    }
}

/// <summary>The built-in schema and AccAI's output compared with NAP's official 1.0.3 package (docs/saft/official/1.0.3).</summary>
public class SaftOfficialPackageTests
{
    private static readonly XNamespace N = SaftExporter.Ns;
    private static string Dir => Path.Combine(AppContext.BaseDirectory, "official", "1.0.3");

    private static string Sha(byte[] b) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(b)).ToLowerInvariant();

    [Fact]
    public void Built_in_schema_is_byte_identical_to_the_official_1_0_3_file()
    {
        var official = File.ReadAllBytes(Path.Combine(Dir, "BG_SAFT_Schema_V_1.0.3.xsd"));
        Assert.Equal("a152c5d02f359d7d1c132121d82db63492eed23cf0475b85f27069a2074d188f", Sha(official));
        Assert.Equal(NapSchemaStore.BuiltInSha256, Sha(official));
        Assert.Equal(official, NapSchemaStore.SchemaBytes("1.0.3"));
        Assert.Equal("e5ca32b5757c3b609694f53e32d541e1fc634404161ed1c9c9e6e18d0fc3a2a8",
            Sha(File.ReadAllBytes(Path.Combine(Dir, "SAF-T_BG_Structure_Definition_V_1.0.3.xlsx"))));
        // NAP's own 1.0.3 file still declares version="1.0.2" on its root; AccAI identifies it by content.
        var root = XDocument.Load(new MemoryStream(official)).Root!;
        Assert.Equal("1.0.2", (string?)root.Attribute("version"));
        Assert.Equal(SaftExporter.Ns, (string?)root.Attribute("targetNamespace"));
        Assert.Equal("1.0.3", NapSchemaStore.ContentVersion(official));
    }

    [Theory]
    [InlineData("VS_SAMPLE_AuditFile_Monthly_V_1.0.2.xml")]
    [InlineData("VS_SAMPLE_AuditFile_Annual_V_1.0.1.xml")]
    [InlineData("VS_SAMPLE_AuditFile_OnDemand_V_1.0.xml")]
    public void Official_sample_files_are_valid_against_1_0_3(string file)
    {
        var errors = SaftExporter.Validate(File.ReadAllBytes(Path.Combine(Dir, file)), new DateOnly(2026, 11, 1));
        Assert.True(errors.Count == 0, string.Join("\n", errors));
    }

    [Fact]
    public void Official_annual_sample_carries_the_1_0_3_asset_changes()
    {
        var doc = XDocument.Load(Path.Combine(Dir, "VS_SAMPLE_AuditFile_Annual_V_1.0.1.xml"));
        Assert.NotEmpty(doc.Descendants(N + "NonDepreciableAssetDetails"));
        var category = int.Parse(doc.Descendants(N + "CategoryTaxDepreciable").First().Value);
        Assert.InRange(category, 0, 7);
    }

    [Fact]
    public async Task Generated_monthly_file_has_the_same_section_order_as_the_official_sample()
    {
        await using var t = await SaftTests.ReadyCompanyAsync();
        SaftTests.SetOwnership(t.Company);
        await t.Db.SaveChangesAsync();
        await SaftTests.AddMonthAsync(t);
        var ours = XDocument.Load(new MemoryStream(await new SaftExporter(t.Db).MonthlyAsync(t.Company.Id, 2026, 3, new DateOnly(2026, 12, 19))));
        var sample = XDocument.Load(Path.Combine(Dir, "VS_SAMPLE_AuditFile_Monthly_V_1.0.2.xml"));
        static string[] Sections(XDocument d) => d.Root!.Elements().Select(e => e.Name.LocalName).ToArray();
        static string[] Children(XDocument d, string name) => d.Root!.Element(N + name)!.Elements().Select(e => e.Name.LocalName).Distinct().ToArray();
        // CorrespondingAccountsReport is Optional (Приложение № 2, sheet "4.1. Corresponding Accounts") and AccAI does not produce it;
        // every other top-level section is present and in the sample's order.
        Assert.Contains("CorrespondingAccountsReport", Sections(sample));
        Assert.Equal(Sections(sample).Where(n => n != "CorrespondingAccountsReport"), Sections(ours));
        Assert.Equal(Children(sample, "SourceDocumentsMonthly"), Children(ours, "SourceDocumentsMonthly"));
        Assert.Equal(sample.Root!.Element(N + "Header")!.Element(N + "AuditFileVersion")!.Value,
            ours.Root!.Element(N + "Header")!.Element(N + "AuditFileVersion")!.Value);
    }
}

/// <summary>Header/Ownership by Приложение № 2 v1.0.3, rows S.O.1–S.O.11.</summary>
public class SaftOwnershipRulesTests
{
    private static Company Firm(int? code) => new() { Name = "Тест ЕООД", Eik = "121684727", City = "София", Iban = "BG80BNBG96611020345678", SaftOwnershipCode = code };

    [Fact]
    public void Codes_are_the_five_defined_in_the_structure_description()
    {
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, SaftOwnershipRules.Codes.Keys.OrderBy(k => k));
        Assert.Equal("Не", SaftOwnershipRules.Codes[5]);
        Assert.Equal("Част от мултинационална група", SaftOwnershipRules.Codes[4]);
        Assert.NotEmpty(SaftOwnershipRules.Problems(Firm(null)));
        Assert.NotEmpty(SaftOwnershipRules.Problems(Firm(6)));
    }

    [Fact]
    public void Part_of_a_group_with_a_foreign_parent_fills_the_Bulgarian_side_with_00()
    {
        var c = Firm(4);
        Assert.NotEmpty(SaftOwnershipRules.Problems(c)); // a parent must be named
        c.SaftUltimateOwnerNameForeignCyrillic = "Майка ГмбХ";
        Assert.NotEmpty(SaftOwnershipRules.Problems(c)); // latin name and country too
        c.SaftUltimateOwnerNameForeignLatin = "Mutter GmbH";
        c.SaftUltimateOwnerCountry = "de";
        Assert.NotEmpty(SaftOwnershipRules.Problems(c)); // ISO code in capitals
        c.SaftUltimateOwnerCountry = "DE";
        Assert.Empty(SaftOwnershipRules.Problems(c));
        var v = SaftOwnershipRules.Values(c);
        Assert.Equal(("00", "00", "Майка ГмбХ", "Mutter GmbH", "DE"),
            (v.UltimateOwnerNameCyrillicBG, v.UltimateOwnerUICBG, v.UltimateOwnerNameCyrillicForeign, v.UltimateOwnerNameLatinForeign, v.CountryForeign));
    }

    [Fact]
    public void Part_of_a_group_cannot_name_itself_as_the_parent()
    {
        var c = Firm(3);
        c.SaftUltimateOwnerNameBg = "Тест ЕООД";
        c.SaftUltimateOwnerUic = "121684727";
        Assert.Contains(SaftOwnershipRules.Problems(c), m => m.Contains("собственото си"));
        c.SaftUltimateOwnerUic = "831641791";
        c.SaftUltimateOwnerNameBg = "Холдинг АД";
        Assert.Empty(SaftOwnershipRules.Problems(c));
        c.SaftUltimateOwnerUic = null;
        Assert.NotEmpty(SaftOwnershipRules.Problems(c)); // name without ЕИК
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    public void Heads_of_groups_and_companies_outside_a_group_get_00_in_S_O_8_to_11_and_S_O_7_is_left_to_the_accountant(int code)
    {
        var c = Firm(code);
        // S.O.7 is not defined for these codes: AccAI asks for it and marks the point NeedsNRAClarification.
        Assert.Contains(SaftOwnershipRules.Problems(c), m => m.Contains("NeedsNRAClarification"));
        Assert.Equal(RegulatoryQuestionStatus.NeedsNRAClarification, SaftOpenQuestions.Ownership.Status);
        c.SaftUltimateOwnerNameBg = "00";
        c.SaftUltimateOwnerUic = "831641791"; // entered by mistake: not used for these codes
        c.SaftUltimateOwnerCountry = "DE";
        Assert.Empty(SaftOwnershipRules.Problems(c));
        var v = SaftOwnershipRules.Values(c);
        Assert.Equal(("00", "00", "00", "00", "00"),
            (v.UltimateOwnerNameCyrillicBG, v.UltimateOwnerUICBG, v.UltimateOwnerNameCyrillicForeign, v.UltimateOwnerNameLatinForeign, v.CountryForeign));
    }

    [Fact]
    public void Mol_is_no_longer_required_because_ContactPerson_is_optional()
    {
        var c = Firm(3);
        c.SaftUltimateOwnerNameBg = "Холдинг АД";
        c.SaftUltimateOwnerUic = "831641791";
        c.Manager = null!; // a company record without a manager, as stored by older versions
        Assert.Empty(SaftExporter.MissingCompanyData(c));
    }

    [Fact]
    public async Task A_file_without_a_Mol_has_no_ContactPerson_and_is_valid()
    {
        await using var t = await SaftTests.ReadyCompanyAsync();
        SaftTests.SetOwnership(t.Company);
        t.Company.Manager = "";
        await t.Db.SaveChangesAsync();
        await SaftTests.AddMonthAsync(t);
        var xml = await new SaftExporter(t.Db).MonthlyAsync(t.Company.Id, 2026, 3, new DateOnly(2026, 12, 19));
        Assert.Empty(XDocument.Load(new MemoryStream(xml)).Root!.Element(XName.Get("Header", SaftExporter.Ns))!.Descendants(XName.Get("ContactPerson", SaftExporter.Ns)));
        var errors = SaftExporter.Validate(xml, new DateOnly(2026, 12, 19));
        Assert.True(errors.Count == 0, string.Join("\n", errors));
    }
}
