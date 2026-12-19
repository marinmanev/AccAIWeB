using AccAI.Core;
using AccAI.Core.Entities;
using AccAI.Core.Vat;
using AccAI.Data.Services;

namespace AccAI.Tests;

/// <summary>
/// Boundary and separation tests for the VAT registration rules: national threshold (art. 96),
/// art. 97g registration and the Union turnover limit (art. 168e) are separate rules.
/// </summary>
public class VatRegistrationRulesTests
{
    private static Document Sale(int id, DateOnly date, decimal amount) => new()
    {
        Id = id, Direction = DocumentDirection.Sale, Status = DocumentStatus.Posted,
        Type = DocumentType.Invoice, Number = id.ToString(), TaxEventDate = date,
        NetAmount = amount, VatTreatment = VatTreatment.Standard,
        Lines = [new DocumentLine { VatRate = 20m }],
    };

    [Theory]
    [InlineData(2026, 51130)]
    [InlineData(2027, 60000)]
    [InlineData(2028, 70000)]
    [InlineData(2029, 75000)]
    public void Turnover_equal_to_the_threshold_is_not_an_exceedance_and_one_cent_more_is(int year, decimal threshold)
    {
        var at = VatTurnoverCalculator.Calculate(year, [Sale(1, new DateOnly(year, 5, 2), threshold)]);
        Assert.False(at.ConfirmedThresholdExceeded);
        Assert.Equal(0m, at.RemainingToThreshold);

        var over = VatTurnoverCalculator.Calculate(year, [Sale(1, new DateOnly(year, 5, 2), threshold), Sale(2, new DateOnly(year, 5, 3), 0.01m)]);
        Assert.True(over.ConfirmedThresholdExceeded);
        Assert.Equal(new DateOnly(year, 5, 3), over.ConfirmedExceedDate);
        Assert.Equal(new DateOnly(year, 5, 4), over.RegistrationEffectiveDate);
        Assert.Equal(new DateOnly(year, 5, 10), over.ApplicationDeadline);
        Assert.Equal(0.01m, over.ConfirmedExcess);
    }

    [Fact]
    public void Turnover_above_the_2026_threshold_but_below_the_2027_threshold_is_not_an_exceedance_in_2027()
    {
        var y2026 = VatTurnoverCalculator.Calculate(2026, [Sale(1, new DateOnly(2026, 3, 1), 55000m)]);
        var y2027 = VatTurnoverCalculator.Calculate(2027, [Sale(1, new DateOnly(2027, 3, 1), 55000m)]);
        Assert.True(y2026.ConfirmedThresholdExceeded);
        Assert.False(y2027.ConfirmedThresholdExceeded);
    }

    [Fact]
    public void Exceedance_on_31_December_gives_a_deadline_in_the_next_year()
    {
        var result = VatTurnoverCalculator.Calculate(2027, [Sale(1, new DateOnly(2027, 12, 31), 60000.01m)]);
        Assert.Equal(new DateOnly(2028, 1, 1), result.RegistrationEffectiveDate);
        Assert.Equal(new DateOnly(2028, 1, 7), result.ApplicationDeadline);
    }

    [Theory]
    [InlineData(2026)]
    [InlineData(2027)]
    [InlineData(2028)]
    [InlineData(2029)]
    public void Every_threshold_has_article_source_period_and_verification_date(int year)
    {
        var rule = VatRegistrationRules.NationalThreshold(year);
        Assert.Equal(VatTurnoverCalculator.ThresholdForYear(year), rule.Amount);
        Assert.Contains("чл. 96", rule.Article);
        Assert.Contains("ДВ бр.", rule.Source);
        Assert.Equal(new DateOnly(year, 1, 1), rule.EffectiveFrom);
        Assert.Equal(new DateOnly(year, 12, 31), rule.EffectiveTo);
        Assert.Equal(year == 2026 ? new DateOnly(2026, 12, 19) : new DateOnly(2026, 12, 18), rule.LastVerified);
        Assert.Equal(year == 2026 ? NormativeConfirmation.ConfirmedByResponsiblePerson : NormativeConfirmation.OfficialText, rule.Confirmation);
    }

    [Fact]
    public void Union_limit_is_exceeded_only_above_100000()
    {
        Assert.False(VatRegistrationRules.ExceedsUnionTurnoverLimit(100000m));
        Assert.True(VatRegistrationRules.ExceedsUnionTurnoverLimit(100000.01m));
        Assert.Throws<ArgumentOutOfRangeException>(() => VatRegistrationRules.ExceedsUnionTurnoverLimit(-1m));
        // The Union limit is a different rule from the national threshold.
        Assert.NotEqual(VatRegistrationRules.UnionTurnoverLimit.Amount, VatRegistrationRules.NationalThreshold(2027).Amount);
        Assert.NotNull(VatRegistrationRules.UnionTurnoverLimit.OpenQuestion);
        // The Union limit is not one of the national thresholds of any year.
        foreach (var year in new[] { 2026, 2027, 2028, 2029 })
            Assert.NotEqual(100000m, VatTurnoverCalculator.ThresholdForYear(year));
    }

    [Theory]
    [InlineData(100000, 100000, true)]
    [InlineData(100000.01, 50000, false)]
    [InlineData(50000, 100000.01, false)]
    public void Eu_sme_scheme_checks_the_union_limit_for_the_previous_and_the_current_year(double previous, double current, bool met)
    {
        var check = VatRegistrationRules.CheckEuSmeScheme((decimal)previous, (decimal)current);
        Assert.Equal(met, check.UnionLimitMet);
        Assert.Equal(met ? 0 : 1, check.Reasons.Count);
        // The destination member state's own conditions are never assumed to be met.
        Assert.NotEmpty(check.NotChecked);
    }

    [Fact]
    public async Task Exceedance_late_in_2027_shows_as_previous_year_in_2028_with_each_years_threshold()
    {
        await using var t = await TestDb.CreateAsync(vatRegistered: false);
        var vat = new VatService(t.Db);
        // 65 000 € in 2027: over the 2027 threshold (60 000) but under the 2028 threshold (70 000).
        await vat.SaveTurnoverAdjustmentAsync(new VatTurnoverAdjustment
        {
            CompanyId = t.Company.Id, Date = new DateOnly(2027, 12, 30), Amount = 65000m,
            Description = "Облагаеми доставки", Decision = VatTurnoverManualDecision.Include,
            LegalBasis = "чл. 168в ЗДДС", EvidenceReference = "Справка № 2",
        });
        var y2028 = await vat.AnnualTurnoverAsync(t.Company.Id, 2028);
        Assert.Equal(70000m, y2028.NationalThreshold);
        Assert.False(y2028.ConfirmedThresholdExceeded);
        Assert.Equal(60000m, y2028.PreviousYear!.NationalThreshold);
        Assert.True(y2028.PreviousYearThresholdExceeded);
        Assert.Equal(new DateOnly(2028, 1, 6), y2028.PreviousYear.ApplicationDeadline);
    }

    [Fact]
    public void Article97g_deadline_is_seven_days_before_the_chargeable_event_regardless_of_turnover()
    {
        var chargeable = new DateOnly(2027, 3, 15);
        var due = VatRegistrationRules.CheckArticle97g(chargeable, isVatRegistered: false, today: new DateOnly(2027, 3, 8));
        Assert.Equal(Article97gState.Due, due.State);
        Assert.Equal(new DateOnly(2027, 3, 8), due.ApplicationDeadline);

        var late = VatRegistrationRules.CheckArticle97g(chargeable, isVatRegistered: false, today: new DateOnly(2027, 3, 9));
        Assert.Equal(Article97gState.Overdue, late.State);

        var registered = VatRegistrationRules.CheckArticle97g(chargeable, isVatRegistered: true, today: new DateOnly(2027, 3, 14));
        Assert.Equal(Article97gState.AlreadyRegistered, registered.State);
    }

    [Fact]
    public void Article97g_is_not_applied_before_it_enters_into_force()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            VatRegistrationRules.CheckArticle97g(new DateOnly(2026, 12, 31), false, new DateOnly(2026, 12, 1)));
        var first = VatRegistrationRules.CheckArticle97g(new DateOnly(2027, 1, 1), false, new DateOnly(2026, 12, 18));
        Assert.Equal(new DateOnly(2026, 12, 25), first.ApplicationDeadline);
    }

    [Fact]
    public async Task Annual_turnover_reports_previous_year_exceedance_separately()
    {
        await using var t = await TestDb.CreateAsync(vatRegistered: false);
        var vat = new VatService(t.Db);
        await vat.SaveTurnoverAdjustmentAsync(new VatTurnoverAdjustment
        {
            CompanyId = t.Company.Id, Date = new DateOnly(2026, 11, 2), Amount = 51130.01m,
            Description = "Облагаеми доставки", Decision = VatTurnoverManualDecision.Include,
            LegalBasis = "чл. 168в ЗДДС", EvidenceReference = "Справка № 1",
        });

        var y2027 = await vat.AnnualTurnoverAsync(t.Company.Id, 2027);
        Assert.False(y2027.ConfirmedThresholdExceeded);
        Assert.NotNull(y2027.PreviousYear);
        Assert.Equal(2026, y2027.PreviousYear!.Year);
        Assert.True(y2027.PreviousYearThresholdExceeded);
        Assert.Equal(new DateOnly(2026, 11, 2), y2027.PreviousYear.ConfirmedExceedDate);

        // 2025 used the old 12-month rule, which the calculator does not model: no previous year for 2026.
        var y2026 = await vat.AnnualTurnoverAsync(t.Company.Id, 2026);
        Assert.Null(y2026.PreviousYear);
        Assert.False(y2026.PreviousYearThresholdExceeded);
    }
}
