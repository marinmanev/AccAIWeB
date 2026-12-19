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
    public void TaxLossRegisterShowsExpiryAndEligibilityForSelectedYear()
    {
        Assert.Equal(2025, AccAI.Core.Closing.TaxLossCalculator.LastEligibleYear(2020));
        Assert.Equal(2031, AccAI.Core.Closing.TaxLossCalculator.LastEligibleYear(2021));
        Assert.Equal(2036, AccAI.Core.Closing.TaxLossCalculator.LastEligibleYear(2026));
        Assert.Equal(2037, AccAI.Core.Closing.TaxLossCalculator.LastEligibleYear(2027));

        Assert.False(AccAI.Core.Closing.TaxLossCalculator.IsEligibleForYear(2026, 2020));
        Assert.True(AccAI.Core.Closing.TaxLossCalculator.IsEligibleForYear(2026, 2021));
        Assert.False(AccAI.Core.Closing.TaxLossCalculator.IsEligibleForYear(2027, 2020));
        Assert.True(AccAI.Core.Closing.TaxLossCalculator.IsEligibleForYear(2027, 2021));
        Assert.True(AccAI.Core.Closing.TaxLossCalculator.IsEligibleForYear(2031, 2021));
        Assert.False(AccAI.Core.Closing.TaxLossCalculator.IsEligibleForYear(2032, 2021));
    }

    [Fact]
    public void TaxLossesUseFiveYearsAndNoSeventyPercentCapThrough2026()
    {
        var losses = new[]
        {
            new AccAI.Core.Closing.TaxLossBalance(1, 2021, 90m),
            new AccAI.Core.Closing.TaxLossBalance(2, 2022, 80m),
            new AccAI.Core.Closing.TaxLossBalance(3, 2020, 500m), // expired before 31.12.2026
        };

        var result = AccAI.Core.Closing.TaxLossCalculator.Calculate(2026, 100m, losses);

        Assert.Equal(170m, result.AvailableLosses);
        Assert.Equal(100m, result.DeductionLimit);
        Assert.Equal(100m, result.Deducted);
        Assert.Equal(0m, result.TaxableProfit);
        Assert.Equal(new[] { 1, 2 }, result.Usages.Select(x => x.TaxLossId));
        Assert.Equal(new[] { 90m, 10m }, result.Usages.Select(x => x.Amount));
    }

    [Fact]
    public void TaxLossesFrom2021RemainEligibleIn2027UnderTransitionBut2020LossDoesNot()
    {
        var losses = new[]
        {
            new AccAI.Core.Closing.TaxLossBalance(1, 2021, 500m),
            new AccAI.Core.Closing.TaxLossBalance(2, 2020, 500m),
            new AccAI.Core.Closing.TaxLossBalance(3, 2027, 500m), // cannot be used in its origin year
        };

        var result = AccAI.Core.Closing.TaxLossCalculator.Calculate(2027, 1000m, losses);

        Assert.Equal(500m, result.AvailableLosses);
        Assert.Equal(700m, result.DeductionLimit);
        Assert.Equal(500m, result.Deducted);
        Assert.Equal(500m, result.TaxableProfit);
        Assert.Equal(new[] { 1 }, result.Usages.Select(x => x.TaxLossId));
    }

    [Fact]
    public void TaxLossesAreUsedOldestFirstAndCappedAtSeventyPercentFrom2027()
    {
        var losses = new[]
        {
            new AccAI.Core.Closing.TaxLossBalance(4, 2024, 600m),
            new AccAI.Core.Closing.TaxLossBalance(2, 2022, 400m),
            new AccAI.Core.Closing.TaxLossBalance(3, 2023, 300m),
        };

        var result = AccAI.Core.Closing.TaxLossCalculator.Calculate(2027, 1000m, losses);

        Assert.Equal(1300m, result.AvailableLosses);
        Assert.Equal(700m, result.DeductionLimit);
        Assert.Equal(700m, result.Deducted);
        Assert.Equal(300m, result.TaxableProfit);
        Assert.Equal(new[] { 2, 3 }, result.Usages.Select(x => x.TaxLossId));
        Assert.Equal(new[] { 400m, 300m }, result.Usages.Select(x => x.Amount));
    }

    [Fact]
    public void TenYearRuleExpiresLossAfterTenthCarryYear()
    {
        var losses = new[]
        {
            new AccAI.Core.Closing.TaxLossBalance(1, 2021, 100m),
            new AccAI.Core.Closing.TaxLossBalance(2, 2022, 100m),
        };

        var firstLossLastYear = AccAI.Core.Closing.TaxLossCalculator.Calculate(2031, 100m, losses);
        var secondLossLastYear = AccAI.Core.Closing.TaxLossCalculator.Calculate(2032, 100m, losses);
        var afterBothExpired = AccAI.Core.Closing.TaxLossCalculator.Calculate(2033, 100m, losses);

        // A 2021 loss can be carried to 2031; a 2022 loss can be carried to 2032.
        Assert.Equal(200m, firstLossLastYear.AvailableLosses);
        Assert.Equal(70m, firstLossLastYear.Deducted);
        Assert.Equal(100m, secondLossLastYear.AvailableLosses);
        Assert.Equal(70m, secondLossLastYear.Deducted);
        Assert.Equal(0m, afterBothExpired.AvailableLosses);
        Assert.Equal(0m, afterBothExpired.Deducted);
    }

    [Fact]
    public async Task TaxLossRegisterAppliesFifoAndCanBeReversedWhenYearIsReopened()
    {
        await using var t = await TestDb.CreateAsync();
        await SetUpAsync(t);
        var svc = new ClosingService(t.Db, t.Ledger);
        await svc.SaveTaxLossAsync(new TaxLossCarryForward
        {
            CompanyId = t.Company.Id, OriginYear = 2020, Amount = 100m, Note = "Истекла загуба за проверка",
        });
        await svc.SaveTaxLossAsync(new TaxLossCarryForward
        {
            CompanyId = t.Company.Id, OriginYear = 2022, Amount = 800m, Note = "Начално салдо от декларация",
        });

        var yearRegister = await svc.TaxLossesAsync(t.Company.Id, 2026);
        var expired = Assert.Single(yearRegister.Where(x => x.OriginYear == 2020));
        Assert.Equal(2025, expired.LastEligibleYear);
        Assert.False(expired.EligibleForSelectedYear);
        var eligible = Assert.Single(yearRegister.Where(x => x.OriginYear == 2022));
        Assert.Equal(2032, eligible.LastEligibleYear);
        Assert.True(eligible.EligibleForSelectedYear);

        var preview = await svc.TaxAsync(t.Company.Id, 2026, new YearEndInputs());
        Assert.Equal(600m, preview.TaxResult);
        Assert.Equal(600m, preview.LossesApplied);
        Assert.Equal(0m, preview.TaxableProfit);

        await svc.CloseYearAsync(t.Company.Id, 2026, new YearEndInputs());
        var register = await svc.TaxLossesAsync(t.Company.Id, 2026);
        Assert.Equal(100m, Assert.Single(register.Where(x => x.OriginYear == 2020)).RemainingAmount);
        Assert.Equal(200m, Assert.Single(register.Where(x => x.OriginYear == 2022)).RemainingAmount);
        var used = Assert.Single(await t.Db.TaxLossApplications.ToListAsync());
        Assert.Equal((2026, 600m), (used.Year, used.Amount));

        await svc.ReopenYearAsync(t.Company.Id, 2026);
        register = await svc.TaxLossesAsync(t.Company.Id, 2026);
        Assert.Equal(100m, Assert.Single(register.Where(x => x.OriginYear == 2020)).RemainingAmount);
        Assert.Equal(800m, Assert.Single(register.Where(x => x.OriginYear == 2022)).RemainingAmount);
        Assert.Empty(await t.Db.TaxLossApplications.ToListAsync());
    }

    [Fact]
    public async Task NegativeTaxResultAutomaticallyCreatesCarryForwardAndReopenRemovesIt()
    {
        await using var t = await TestDb.CreateAsync();
        await SetUpAsync(t);
        var svc = new ClosingService(t.Db, t.Ledger);

        var tax = await svc.CloseYearAsync(t.Company.Id, 2026, new YearEndInputs(OtherDecreases: 800m));

        Assert.Equal(-200m, tax.TaxResult);
        var loss = Assert.Single(await svc.TaxLossesAsync(t.Company.Id));
        Assert.Equal((2026, 200m, true), (loss.OriginYear, loss.RemainingAmount, loss.GeneratedBySystem));

        await svc.ReopenYearAsync(t.Company.Id, 2026);
        Assert.Empty(await svc.TaxLossesAsync(t.Company.Id));
    }

    [Fact]
    public async Task ResearchDevelopmentExpensesReceiveTwentyFivePercentAdditionalDeductionOnlyWhenEligible()
    {
        await using var t = await TestDb.CreateAsync();
        await SetUpAsync(t);
        var svc = new ClosingService(t.Db, t.Ledger);

        await svc.SaveResearchDevelopmentExpenseAsync(new TaxResearchDevelopmentExpense
        {
            CompanyId = t.Company.Id, Year = 2026,
            Description = "Приложни изследвания – проект A",
            ActivityKind = ResearchDevelopmentActivityKind.AppliedResearch,
            Amount = 1000m,
            OtherRequirementsConfirmed = true,
            EvidenceReference = "R&D/A-2026",
        });
        await svc.SaveResearchDevelopmentExpenseAsync(new TaxResearchDevelopmentExpense
        {
            CompanyId = t.Company.Id, Year = 2026,
            Description = "Разход с публично финансиране",
            ActivityKind = ResearchDevelopmentActivityKind.Development,
            Amount = 800m,
            HasPublicFinancialAid = true,
            OtherRequirementsConfirmed = true,
            EvidenceReference = "Grant/B-2026",
        });
        await svc.SaveResearchDevelopmentExpenseAsync(new TaxResearchDevelopmentExpense
        {
            CompanyId = t.Company.Id, Year = 2026,
            Description = "Разход, включен в стойността на ДНА",
            ActivityKind = ResearchDevelopmentActivityKind.Development,
            Amount = 500m,
            CapitalizedAsIntangibleAsset = true,
            OtherRequirementsConfirmed = true,
            EvidenceReference = "Intangible/C-2026",
        });
        await svc.SaveResearchDevelopmentExpenseAsync(new TaxResearchDevelopmentExpense
        {
            CompanyId = t.Company.Id, Year = 2026,
            Description = "Разход без потвърдени допълнителни условия",
            ActivityKind = ResearchDevelopmentActivityKind.FundamentalResearch,
            Amount = 400m,
            OtherRequirementsConfirmed = false,
            EvidenceReference = "Research/D-2026",
        });

        var tax = await svc.TaxAsync(t.Company.Id, 2026, new YearEndInputs());
        Assert.Equal(250m, tax.ResearchDevelopmentReduction);
        Assert.Equal(350m, tax.TaxResult);
        Assert.Equal(350m, tax.TaxableProfit);
        Assert.Equal(35m, tax.Tax);

        var rows = await svc.ResearchDevelopmentExpensesAsync(t.Company.Id, 2026);
        Assert.Equal(4, rows.Count);
        Assert.Equal(250m, Assert.Single(rows.Where(x => x.QualifiesForArt69Paragraph1)).AdditionalReduction);
        Assert.Equal(3, rows.Count(x => !x.QualifiesForArt69Paragraph1));
    }

    [Fact]
    public async Task ContractedResearchDevelopmentRequiresMarketTermsConfirmation()
    {
        await using var t = await TestDb.CreateAsync();
        await SetUpAsync(t);
        var svc = new ClosingService(t.Db, t.Ledger);

        var error = await Assert.ThrowsAsync<ValidationFailedException>(() =>
            svc.SaveResearchDevelopmentExpenseAsync(new TaxResearchDevelopmentExpense
            {
                CompanyId = t.Company.Id, Year = 2026,
                Description = "Възложена развойна дейност",
                ActivityKind = ResearchDevelopmentActivityKind.Development,
                Amount = 1000m,
                IsContracted = true,
                MarketTermsConfirmed = false,
                OtherRequirementsConfirmed = true,
            }));

        Assert.Contains(error.Errors, x => x.Contains("пазарни условия"));
    }

    [Fact]
    public async Task ResearchDevelopmentExpensesCannotBeChangedWhileYearIsClosed()
    {
        await using var t = await TestDb.CreateAsync();
        await SetUpAsync(t);
        var svc = new ClosingService(t.Db, t.Ledger);
        await svc.SaveResearchDevelopmentExpenseAsync(new TaxResearchDevelopmentExpense
        {
            CompanyId = t.Company.Id, Year = 2026,
            Description = "Приложни изследвания",
            ActivityKind = ResearchDevelopmentActivityKind.AppliedResearch,
            Amount = 1000m,
            OtherRequirementsConfirmed = true,
        });
        await svc.CloseYearAsync(t.Company.Id, 2026, new YearEndInputs());

        var expense = Assert.Single(await svc.ResearchDevelopmentExpensesAsync(t.Company.Id, 2026));
        var error = await Assert.ThrowsAsync<ValidationFailedException>(() => svc.DeleteResearchDevelopmentExpenseAsync(t.Company.Id, expense.Id));
        Assert.Contains(error.Errors, x => x.Contains("Финансовата година е приключена"));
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
