using AccAI.Core.Assets;
using AccAI.Core.Documents;
using AccAI.Core.Entities;
using AccAI.Core.Ledger;
using AccAI.Core.Vat;
using AccAI.Data.Services;
using AccAI.Web.Components.Shared;
using InventoryPage = AccAI.Web.Components.Pages.Inventory;

namespace AccAI.Tests.Nomenclatures;

/// <summary>
/// The program's own nomenclatures: chart of accounts template, document and VAT enums, tax categories, item kinds,
/// stock movements, VAT rates and EU countries. The numeric values are stored in the database, so they must never
/// change; every value must have a label and a posting/reporting rule; an undefined value must be refused.
/// </summary>
public class OtherNomenclatureTests
{
    [Fact]
    public void Chart_of_accounts_template_has_57_unique_accounts_with_valid_parents_and_types()
    {
        var items = ChartOfAccountsTemplate.Items;
        Assert.Equal(57, items.Count);
        Assert.Equal(items.Count, items.Select(i => i.Code).Distinct().Count());
        Assert.All(items, i =>
        {
            Assert.Matches("^[1-7][0-9]{2,3}$", i.Code);
            Assert.False(string.IsNullOrWhiteSpace(i.Name));
            Assert.True(Enum.IsDefined(i.Type));
            if (i.ParentCode is { } p)
            {
                Assert.Contains(items, x => x.Code == p);
                Assert.StartsWith(p, i.Code);
            }
        });
        // Every account used by the automatic posting rules is in the template.
        foreach (var f in typeof(ChartOfAccountsTemplate.Codes).GetFields())
            Assert.Contains(items, i => i.Code == (string)f.GetValue(null)!);
        // Group accounts (with children) cannot be posted to.
        var accounts = ChartOfAccountsTemplate.CreateFor(1);
        Assert.All(accounts.Where(a => items.Any(i => i.ParentCode == a.Code)), a => Assert.False(a.AllowPosting));
    }

    [Fact]
    public void Stored_enum_values_never_change()
    {
        Assert.Equal([0, 1, 2, 3], Enum.GetValues<DocumentType>().Select(v => (int)v));
        Assert.Equal([0, 10, 11, 12, 13, 14, 15, 16, 20, 21, 22, 23, 24], Enum.GetValues<VatTreatment>().Select(v => (int)v));
        Assert.Equal([0, 1, 2, 3, 4], Enum.GetValues<ReducedVatCategory>().Select(v => (int)v));
        Assert.Equal([1, 2, 3, 4, 5, 6, 7], Enum.GetValues<TaxCategory>().Select(v => (int)v));
        Assert.Equal([0, 1, 2, 3], Enum.GetValues<ItemKind>().Select(v => (int)v));
        Assert.Equal([0, 1, 2, 3, 4, 5, 6, 7], Enum.GetValues<StockMovementKind>().Select(v => (int)v));
        Assert.Equal(["Receipt", "Issue", "Sale", "SaleReturn", "PurchaseReturn", "TransferIn", "TransferOut", "Adjustment"], Enum.GetNames<StockMovementKind>());
        Assert.Equal([0, 1, 2, 3], Enum.GetValues<MinimumIncomePersonnel>().Select(v => (int)v));
    }

    [Fact]
    public void Every_document_type_has_a_name_a_print_title_and_a_VAT_ledger_code()
    {
        var codes = new HashSet<string>();
        foreach (var t in Enum.GetValues<DocumentType>())
        {
            Assert.NotEqual(t.ToString(), DocumentService.TypeName(t));
            Assert.NotEqual(t.ToString(), AccAI.Printing.InvoicePdf.Title(t));
            Assert.True(codes.Add(VatLedgerBuilder.DocTypeCode(t)));
        }
        Assert.Equal(["01", "02", "03", "09"], codes);
        Assert.Throws<ArgumentOutOfRangeException>(() => VatLedgerBuilder.DocTypeCode((DocumentType)99));
    }

    [Fact]
    public void Every_VAT_treatment_has_a_label_and_belongs_to_sales_or_purchases()
    {
        foreach (var t in Enum.GetValues<VatTreatment>())
        {
            Assert.NotEqual(t.ToString(), Labels.Treatment(t));
            var sale = DocumentValidator.VatTreatmentAllowed(DocumentDirection.Sale, t);
            var purchase = DocumentValidator.VatTreatmentAllowed(DocumentDirection.Purchase, t);
            Assert.True(sale || purchase);
            Assert.Equal(t == VatTreatment.Standard, sale && purchase);
        }
    }

    [Fact]
    public void Every_reduced_VAT_category_has_a_label()
    {
        foreach (var c in Enum.GetValues<ReducedVatCategory>().Where(c => c != ReducedVatCategory.None))
            Assert.NotEqual("—", AccAI.Web.Components.Shared.DocumentDialog.ReducedVatCategoryText(c));
        Assert.Equal("—", AccAI.Web.Components.Shared.DocumentDialog.ReducedVatCategoryText((ReducedVatCategory)99));
    }

    [Fact]
    public void Every_tax_category_has_its_statutory_maximum_rate()
    {
        // чл. 55, ал. 1 ЗКПО.
        var expected = new Dictionary<TaxCategory, decimal>
        {
            [TaxCategory.I] = 4m, [TaxCategory.II] = 30m, [TaxCategory.III] = 10m, [TaxCategory.IV] = 50m,
            [TaxCategory.V] = 25m, [TaxCategory.VI] = 33.33m, [TaxCategory.VII] = 15m,
        };
        Assert.Equal(expected.Keys.Order(), Enum.GetValues<TaxCategory>());
        foreach (var (c, rate) in expected) Assert.Equal(rate, DepreciationCalculator.MaxTaxRate(c));
    }

    [Fact]
    public void Every_item_kind_has_a_label_and_stocked_kinds_have_accounts()
    {
        var template = ChartOfAccountsTemplate.Items.Select(i => i.Code).ToHashSet();
        foreach (var k in Enum.GetValues<ItemKind>())
        {
            Assert.NotEqual("невалиден вид", InventoryPage.KindText(k));
            if (k == ItemKind.Service) continue;
            Assert.Contains(InventoryService.InventoryAccountCode(k), template);
            Assert.Contains(InventoryService.CostAccountCode(k), template);
        }
        Assert.Equal("невалиден вид", InventoryPage.KindText((ItemKind)9));
        Assert.Throws<ArgumentOutOfRangeException>(() => InventoryService.InventoryAccountCode((ItemKind)9));
    }

    [Fact]
    public void VAT_rates_are_20_9_and_0_percent()
    {
        Assert.Equal([20m, 9m, 0m], DocumentValidator.AllowedVatRates);
    }

    [Fact]
    public void EU_member_states_are_the_27_ISO_codes()
    {
        string[] eu = ["AT", "BE", "BG", "CY", "CZ", "DE", "DK", "EE", "ES", "FI", "FR", "GR", "HR", "HU", "IE", "IT",
                       "LT", "LU", "LV", "MT", "NL", "PL", "PT", "RO", "SE", "SI", "SK"];
        Assert.All(eu, c => Assert.True(Countries.IsEuMember(c), c));
        Assert.All(new[] { "GB", "NO", "CH", "EL", "XI", "TR", "" }, c => Assert.False(Countries.IsEuMember(c), c));
    }

    [Fact]
    public void Undefined_enum_values_from_the_database_or_a_form_are_refused()
    {
        var company = new Company { IsVatRegistered = true };
        Document Doc() => new()
        {
            ContactId = 1, Direction = DocumentDirection.Purchase, Type = DocumentType.Invoice, Number = "123",
            IssueDate = new DateOnly(2026, 9, 1), TaxEventDate = new DateOnly(2026, 9, 1),
            Lines = { new DocumentLine { Description = "Услуга", Quantity = 1, UnitPrice = 10, VatRate = 20, AccountId = 1 } },
        };
        Assert.Empty(DocumentValidator.Validate(Doc(), company));
        var d = Doc(); d.Type = (DocumentType)42;
        Assert.Contains(DocumentValidator.Validate(d, company), e => e.Contains("вид документ"));
        d = Doc(); d.VatTreatment = (VatTreatment)99;
        Assert.Contains(DocumentValidator.Validate(d, company), e => e.Contains("третиране"));
        d = Doc(); d.VatTreatment = VatTreatment.Export; // a sales treatment on a purchase
        Assert.Contains(DocumentValidator.Validate(d, company), e => e.Contains("продажби"));
        d = Doc(); d.Direction = (DocumentDirection)7;
        Assert.Contains(DocumentValidator.Validate(d, company), e => e.Contains("посока"));
        d = Doc(); d.PaymentMethod = (PaymentMethod)9;
        Assert.Contains(DocumentValidator.Validate(d, company), e => e.Contains("плащане"));
        d = Doc(); d.Lines[0].ReducedVatCategory = (ReducedVatCategory)77;
        Assert.Contains(DocumentValidator.Validate(d, company), e => e.Contains("невалидно основание"));
    }

    [Fact]
    public async Task Undefined_item_kind_and_tax_category_are_refused_by_the_services()
    {
        await using var t = await TestDb.CreateAsync();
        var item = new Item { CompanyId = t.Company.Id, Code = "X1", Name = "Тест", Kind = (ItemKind)9, VatRate = 20 };
        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => new InventoryService(t.Db).SaveItemAsync(item));
        Assert.Contains(ex.Errors, e => e.Contains("вид артикул"));

        var asset = new FixedAsset
        {
            CompanyId = t.Company.Id, Code = "DA1", Name = "Тест", Cost = 1000m, UsefulLifeMonths = 12, TaxCategory = (TaxCategory)8,
            AcquisitionDate = new DateOnly(2026, 1, 1), InUseDate = new DateOnly(2026, 1, 1),
        };
        ex = await Assert.ThrowsAsync<ValidationFailedException>(() => new FixedAssetService(t.Db, t.Ledger).SaveAsync(asset));
        Assert.Contains(ex.Errors, e => e.Contains("данъчна категория"));
    }
}
