using AccAI.Core.Entities;
using AccAI.Data.Services;

namespace AccAI.Tests;

public class LedgerTests
{
    private static DateOnly D(int m, int d) => new(2026, m, d);

    [Fact]
    public async Task NewCompanyGetsChartAndFiscalYear()
    {
        await using var t = await TestDb.CreateAsync();
        var accounts = await t.Accounts.ListAsync(t.Company.Id);
        Assert.Contains(accounts, a => a.Code == "411" && a.RequiresContact);
        var vat = accounts.Single(a => a.Code == "453");
        Assert.False(vat.AllowPosting);
        Assert.Equal(vat.Id, accounts.Single(a => a.Code == "4532").ParentId);
        Assert.Single(t.Db.FiscalYears);
    }

    [Fact]
    public async Task PostsBalancedEntryWithSequentialNumbers()
    {
        await using var t = await TestDb.CreateAsync();
        var cash = await t.Acc("501");
        var capital = await t.Acc("101");

        var e1 = await t.Ledger.PostAsync(Entry(t, D(1, 5), (cash, 5000, 0), (capital, 0, 5000)));
        var e2 = await t.Ledger.PostAsync(Entry(t, D(1, 6), (cash, 10, 0), (capital, 0, 10)));
        Assert.Equal(1, e1.Number);
        Assert.Equal(2, e2.Number);
    }

    [Fact]
    public async Task RejectsUnbalancedGroupAndMissingContact()
    {
        await using var t = await TestDb.CreateAsync();
        var cash = await t.Acc("501");
        var group = await t.Acc("453");
        var customers = await t.Acc("411");

        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() =>
            t.Ledger.PostAsync(Entry(t, D(2, 1), (cash, 100, 0), (group, 0, 50), (customers, 0, 40))));
        Assert.Contains(ex.Errors, e => e.Contains("не е балансирана"));
        Assert.Contains(ex.Errors, e => e.Contains("групова"));
        Assert.Contains(ex.Errors, e => e.Contains("изисква контрагент"));
    }

    [Fact]
    public async Task RejectsDatesOutsideOpenYearOrLockedPeriod()
    {
        await using var t = await TestDb.CreateAsync();
        var cash = await t.Acc("501");
        var capital = await t.Acc("101");

        await Assert.ThrowsAsync<ValidationFailedException>(() =>
            t.Ledger.PostAsync(Entry(t, new DateOnly(2025, 12, 31), (cash, 1, 0), (capital, 0, 1))));

        var fy = t.Db.FiscalYears.Single();
        await new CompanyService(t.Db).LockPeriodAsync(fy.Id, D(1, 31));
        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() =>
            t.Ledger.PostAsync(Entry(t, D(1, 15), (cash, 1, 0), (capital, 0, 1))));
        Assert.Contains(ex.Errors, e => e.Contains("заключен"));
    }

    [Fact]
    public async Task ReversalSwapsSidesAndCanOnlyHappenOnce()
    {
        await using var t = await TestDb.CreateAsync();
        var cash = await t.Acc("501");
        var capital = await t.Acc("101");
        var e = await t.Ledger.PostAsync(Entry(t, D(3, 1), (cash, 200, 0), (capital, 0, 200)));

        var r = await t.Ledger.ReverseAsync(e.Id, D(3, 2), "грешка");
        Assert.Equal(e.Id, r.ReversesEntryId);
        Assert.Equal(200, r.Lines.Single(l => l.AccountId == cash.Id).Credit);
        await Assert.ThrowsAsync<ValidationFailedException>(() => t.Ledger.ReverseAsync(e.Id, D(3, 3)));

        var tb = await t.Ledger.TrialBalanceAsync(t.Company.Id, D(1, 1), D(12, 31));
        var cashRow = tb.Single(x => x.Code == "501");
        Assert.Equal(200, cashRow.TurnoverDebit);
        Assert.Equal(200, cashRow.TurnoverCredit);
        Assert.Equal(0, cashRow.ClosingDebit);
    }

    [Fact]
    public async Task TrialBalanceSplitsOpeningAndTurnover()
    {
        await using var t = await TestDb.CreateAsync();
        var cash = await t.Acc("501");
        var capital = await t.Acc("101");
        var services = await t.Acc("602");
        await t.Ledger.PostAsync(Entry(t, D(1, 2), (cash, 1000, 0), (capital, 0, 1000)));
        await t.Ledger.PostAsync(Entry(t, D(2, 10), (services, 300, 0), (cash, 0, 300)));

        var tb = await t.Ledger.TrialBalanceAsync(t.Company.Id, D(2, 1), D(2, 28));
        var row = tb.Single(r => r.Code == "501");
        Assert.Equal(1000, row.OpeningDebit);
        Assert.Equal(300, row.TurnoverCredit);
        Assert.Equal(700, row.ClosingDebit);
        Assert.Equal(tb.Where(r => r.Code.Length == 3).Sum(r => r.ClosingDebit), tb.Where(r => r.Code.Length == 3).Sum(r => r.ClosingCredit));

        var card = await t.Ledger.AccountCardAsync(cash.Id, D(2, 1), D(2, 28));
        Assert.Equal(1000, card[0].Balance);
        Assert.Equal(700, card[^1].Balance);
    }

    [Fact]
    public async Task SubAccountTurnsParentIntoGroup()
    {
        await using var t = await TestDb.CreateAsync();
        var bank = await t.Acc("503");
        var sub = await t.Accounts.AddSubAccountAsync(bank.Id, "503.1", "Банка ДСК");
        Assert.False((await t.Acc("503")).AllowPosting);

        var capital = await t.Acc("101");
        await t.Ledger.PostAsync(Entry(t, D(4, 1), (sub, 50, 0), (capital, 0, 50)));
        var tb = await t.Ledger.TrialBalanceAsync(t.Company.Id, D(1, 1), D(12, 31));
        Assert.Equal(50, tb.Single(r => r.Code == "503").ClosingDebit);
    }

    private static JournalEntry Entry(TestDb t, DateOnly date, params (Account Acc, decimal Dt, decimal Ct)[] lines) => new()
    {
        CompanyId = t.Company.Id,
        Date = date,
        Description = "тест",
        Lines = lines.Select(l => new JournalLine { AccountId = l.Acc.Id, Debit = l.Dt, Credit = l.Ct }).ToList(),
    };
}
