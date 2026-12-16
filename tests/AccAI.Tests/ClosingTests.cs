using AccAI.Core.Entities;
using AccAI.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Tests;

public class ClosingTests
{
    private static readonly DateOnly Day = new(2026, 6, 10);

    private static async Task SetUpAsync(TestDb t)
    {
        var customer = await t.AddContactAsync();
        var supplier = await t.AddContactAsync("Доставчик ООД", "200000002");
        await PostAsync(t, new Document
        {
            CompanyId = t.Company.Id, Direction = DocumentDirection.Sale, Type = DocumentType.Invoice, IssueDate = Day, TaxEventDate = Day,
            ContactId = customer.Id,
            Lines = { new DocumentLine { Description = "Услуга", Quantity = 1, UnitPrice = 1000m, VatRate = 20, AccountId = (await t.Acc("703")).Id } },
        });
        await PostAsync(t, new Document
        {
            CompanyId = t.Company.Id, Direction = DocumentDirection.Purchase, Type = DocumentType.Invoice, Number = "0000000777",
            IssueDate = Day, TaxEventDate = Day, ContactId = supplier.Id,
            Lines = { new DocumentLine { Description = "Наем", Quantity = 1, UnitPrice = 400m, VatRate = 20, AccountId = (await t.Acc("602")).Id } },
        });
    }

    [Fact]
    public async Task StatementsBeforeClosingBalance()
    {
        await using var t = await TestDb.CreateAsync();
        await SetUpAsync(t);
        var (balance, income) = await new ClosingService(t.Db, t.Ledger).StatementsAsync(t.Company.Id, 2026);
        decimal B(string k) => balance.Single(l => l.Key == k).Current;
        decimal I(string k) => income.Single(l => l.Key == k).Current;
        Assert.Equal(1280m, B("A.T"));
        Assert.Equal(1280m, B("P.T"));
        Assert.Equal(600m, B("P.A.VI"));
        Assert.Equal(680m, B("P.C"));
        Assert.Equal((1000m, 400m, 600m), (I("R.1"), I("E.2"), I("NET")));
    }

    [Fact]
    public async Task ClosingBooksTaxClosesAccountsAndCarriesResult()
    {
        await using var t = await TestDb.CreateAsync();
        await SetUpAsync(t);
        var svc = new ClosingService(t.Db, t.Ledger);

        var tax = await svc.CloseYearAsync(t.Company.Id, 2026, new YearEndInputs());
        Assert.Equal((600m, 60m), (tax.TaxableProfit, tax.Tax));

        var years = await t.Db.FiscalYears.Where(f => f.CompanyId == t.Company.Id).OrderBy(f => f.Year).ToListAsync();
        Assert.True(years[0].IsClosed);
        Assert.Equal(2027, years[1].Year);

        var tb = await t.Ledger.TrialBalanceAsync(t.Company.Id, new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31));
        decimal Close(string code) => tb.Where(r => r.Code == code).Sum(r => r.ClosingDebit - r.ClosingCredit);
        Assert.Equal(-540m, Close("121"));
        Assert.Equal(0m, Close("123"));
        Assert.Equal(0m, Close("703"));
        Assert.Equal(0m, Close("602"));
        Assert.Equal(-60m, Close("452"));

        var (balance, income) = await svc.StatementsAsync(t.Company.Id, 2026);
        Assert.Equal(1000m, income.Single(l => l.Key == "R.1").Current); // closing entries are left out
        Assert.Equal(540m, income.Single(l => l.Key == "NET").Current);
        Assert.Equal(balance.Single(l => l.Key == "A.T").Current, balance.Single(l => l.Key == "P.T").Current);

        var (b2027, _) = await svc.StatementsAsync(t.Company.Id, 2027);
        Assert.Equal(540m, b2027.Single(l => l.Key == "P.A.V").Current);
        Assert.Equal(540m, b2027.Single(l => l.Key == "P.A.VI").Previous);

        var contactId = (await t.Db.Contacts.FirstAsync()).Id;
        var rent = (await t.Acc("602")).Id;
        await Assert.ThrowsAsync<ValidationFailedException>(() => PostAsync(t, new Document
        {
            CompanyId = t.Company.Id, Direction = DocumentDirection.Purchase, Type = DocumentType.Invoice, Number = "1",
            IssueDate = Day, TaxEventDate = Day, ContactId = contactId,
            Lines = { new DocumentLine { Description = "x", Quantity = 1, UnitPrice = 1m, VatRate = 20, AccountId = rent } },
        }));

        await svc.ReopenYearAsync(t.Company.Id, 2026);
        tb = await t.Ledger.TrialBalanceAsync(t.Company.Id, new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31));
        Assert.Equal(0m, Close("121"));
        Assert.Equal(-1000m, Close("703"));
        Assert.Equal(0m, Close("691"));
    }

    [Fact]
    public void TaxAdjustmentsAndLosses()
    {
        var t = new AccAI.Core.Closing.TaxComputation(1000m, 200m, 300m, 50m, 0m, 400m);
        Assert.Equal(950m, t.TaxResult);
        Assert.Equal(550m, t.TaxableProfit);
        Assert.Equal(55m, t.Tax);
        Assert.Equal(0m, new AccAI.Core.Closing.TaxComputation(-100m, 0, 0, 0, 0, 0).Tax);
    }

    private static async Task PostAsync(TestDb t, Document d)
    {
        await t.Documents.SaveDraftAsync(d);
        await t.Documents.PostAsync(d.Id);
    }
}

public class StatementsPdfTests
{
    [Fact]
    public void RendersPdf()
    {
        var lines = new List<AccAI.Core.Closing.StatementLine> { new("A.T", "СУМА НА АКТИВА", 1280m, 0m, 0, true) };
        var pdf = AccAI.Printing.StatementsPdf.Render(new Company { Name = "Тест ЕООД", Eik = "121684727" }, 2026, lines, lines);
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(pdf, 0, 4));
    }
}
