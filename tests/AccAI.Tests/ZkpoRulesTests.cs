using AccAI.Core.Assets;
using AccAI.Core.Closing;
using AccAI.Core.Entities;
using AccAI.Data.Services;

namespace AccAI.Tests;

/// <summary>
/// ЗКПО changes published in ДВ бр. 110 от 08.12.2026: 1000-euro threshold for tax depreciable assets acquired from
/// 01.01.2027 (§ 1, § 50), the 2027–2029 special depreciation for AI / HPC / server assets (§ 49), and loss carry-forward
/// over 10 years with a 70% cap from 2027 (чл. 70–71, § 48). Expected figures are computed by hand in the comments.
/// </summary>
public class ZkpoRulesTests
{
    private static FixedAsset Asset(decimal cost, DateOnly acquired, TaxCategory category = TaxCategory.IV, int lifeMonths = 24) => new()
    {
        CompanyId = 1, Code = "ДМА-1", Name = "Актив", AssetAccountId = 1,
        AcquisitionDate = acquired, InUseDate = acquired, Cost = cost, UsefulLifeMonths = lifeMonths, TaxCategory = category,
    };

    private static FixedAsset Server(DateOnly acquired, decimal cost = 12000m, TaxCategory category = TaxCategory.IV)
    {
        var a = Asset(cost, acquired, category, 60);
        a.Name = "GPU сървър";
        a.AiHpcRegime = true;
        a.AiHpcPurpose = AiHpcPurpose.HighPerformanceComputing;
        a.AiHpcNewAndUnused = true;
        a.AiHpcOtherRegimeNotApplied = true;
        a.AiHpcTechnicalSpecification = "8 x GPU ускорителя, 2 x 64-ядрени процесора, 2 TB RAM, стелаж 4U";
        a.AiHpcEvidenceReference = "Техническа спецификация, ППП № 7/2027, проект за ИИ модел";
        return a;
    }

    [Theory]
    [InlineData(2026, 5, 10, 357.89, false)] // 700 лв. = 357.90 евро before 2027
    [InlineData(2026, 5, 10, 357.90, true)]
    [InlineData(2026, 12, 31, 500.00, true)]  // acquired in 2026: old threshold
    [InlineData(2027, 1, 1, 500.00, false)]   // acquired from 2027: 1000 евро
    [InlineData(2027, 1, 1, 999.99, false)]
    [InlineData(2027, 1, 1, 1000.00, true)]
    public void Tax_depreciable_threshold_depends_on_the_acquisition_date(int y, int m, int d, double cost, bool depreciable)
    {
        var a = Asset((decimal)cost, new DateOnly(y, m, d));
        Assert.Equal(depreciable, DepreciationCalculator.IsTaxDepreciable(a));
    }

    [Fact]
    public void Below_the_threshold_tax_follows_the_accounting_depreciation()
    {
        // 960 евро acquired in 2027, 24 months: accounting 40 a month; category IV would give 40 too, so use VII (15% = 12 a month).
        var a = Asset(960m, new DateOnly(2027, 2, 1), TaxCategory.VII);
        var plan = DepreciationCalculator.Plan(a);
        Assert.All(plan, l => Assert.Equal(l.Accounting, l.Tax));
        Assert.Equal(40m, plan[0].Tax);
        // The same asset acquired in December 2026 is above 357.90 and uses 15%: 960 x 15% / 12 = 12.
        Assert.Equal(12m, DepreciationCalculator.Plan(Asset(960m, new DateOnly(2026, 12, 1), TaxCategory.VII))[0].Tax);
    }

    [Fact]
    public void Special_regime_doubles_the_rate_only_in_2027_to_2029()
    {
        // Category VII 15% -> 30% in 2027–2029. 12000 put in use 15.01.2027, tax depreciation from February 2027.
        var a = Server(new DateOnly(2027, 1, 15), category: TaxCategory.VII);
        Assert.Empty(DepreciationCalculator.AiHpcRegimeErrors(a));
        Assert.Equal((30m, 30m, 15m), (DepreciationCalculator.MaxTaxRate(a, 2027), DepreciationCalculator.MaxTaxRate(a, 2029), DepreciationCalculator.MaxTaxRate(a, 2030)));
        var plan = DepreciationCalculator.Plan(a);
        decimal Year(int y) => plan.Where(l => l.Year == y).Sum(l => l.Tax);
        // 300 a month: 11 months of 2027 = 3300, 2028 = 3600, 2029 = 3600; 2030 back to 150 a month for the last 1500.
        Assert.Equal((3300m, 3600m, 3600m, 1500m), (Year(2027), Year(2028), Year(2029), Year(2030)));
        Assert.Equal(new DateOnly(2030, 10, 1), plan.Where(l => l.Tax > 0).Select(l => new DateOnly(l.Year, l.Month, 1)).Max());

        // Category IV 50% doubles to the 100% ceiling: 1000 a month from March 2027, fully written off by February 2028.
        var gpu = Server(new DateOnly(2027, 2, 10));
        Assert.Equal(100m, DepreciationCalculator.MaxTaxRate(gpu, 2028));
        var gpuPlan = DepreciationCalculator.Plan(gpu);
        Assert.Equal(1000m, gpuPlan[0].Tax);
        Assert.Equal(12000m, gpuPlan.Where(l => l.Year < 2028 || l.Month <= 2).Sum(l => l.Tax));
    }

    [Fact]
    public void Special_regime_is_never_applied_automatically_to_computers_or_servers()
    {
        var a = Server(new DateOnly(2027, 3, 1));
        a.AiHpcRegime = false;
        Assert.Equal(50m, DepreciationCalculator.MaxTaxRate(a, 2027));
        Assert.Equal(500m, DepreciationCalculator.Plan(a)[0].Tax); // 12000 x 50% / 12
    }

    [Fact]
    public void Ineligible_assets_cannot_use_the_special_regime()
    {
        // Acquired in 2026.
        var early = Server(new DateOnly(2026, 12, 1));
        Assert.Contains(DepreciationCalculator.AiHpcRegimeErrors(early), e => e.Contains("01.01.2027"));
        Assert.Equal(50m, DepreciationCalculator.MaxTaxRate(early, 2027));

        // Used, undocumented, no purpose, other regime not excluded.
        var used = Server(new DateOnly(2027, 3, 1));
        used.AiHpcNewAndUnused = false;
        used.AiHpcTechnicalSpecification = " ";
        used.AiHpcEvidenceReference = null;
        used.AiHpcPurpose = AiHpcPurpose.None;
        used.AiHpcOtherRegimeNotApplied = false;
        var errors = DepreciationCalculator.AiHpcRegimeErrors(used);
        Assert.Equal(5, errors.Count);
        Assert.Equal(50m, DepreciationCalculator.MaxTaxRate(used, 2027));

        // Below the 1000-euro threshold.
        var cheap = Server(new DateOnly(2027, 3, 1), cost: 900m);
        Assert.Contains(DepreciationCalculator.AiHpcRegimeErrors(cheap), e => e.Contains("прага"));
    }

    [Fact]
    public async Task The_service_refuses_an_undocumented_special_regime_and_a_rate_above_the_doubled_maximum()
    {
        await using var t = await TestDb.CreateAsync();
        var svc = new FixedAssetService(t.Db, t.Ledger);
        var account = (await t.Acc("204")).Id;
        var bad = Server(new DateOnly(2027, 3, 1));
        bad.CompanyId = t.Company.Id;
        bad.AssetAccountId = account;
        bad.AiHpcEvidenceReference = "";
        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => svc.SaveAsync(bad));
        Assert.Contains(ex.Errors, e => e.Contains("документите"));

        var ok = Server(new DateOnly(2027, 3, 1));
        ok.CompanyId = t.Company.Id;
        ok.AssetAccountId = account;
        ok.TaxRateOverride = 100.01m;
        ex = await Assert.ThrowsAsync<ValidationFailedException>(() => svc.SaveAsync(ok));
        Assert.Contains(ex.Errors, e => e.Contains("100"));
        ok.TaxRateOverride = 80m;
        await svc.SaveAsync(ok);
        // 80% chosen for 2027–2029; from 2030 the normal 50% ceiling applies again.
        Assert.Equal((80m, 50m), (DepreciationCalculator.TaxRate(ok, 2027), DepreciationCalculator.TaxRate(ok, 2030)));
    }

    // ---------- Loss carry-forward ----------

    private static TaxLossBalance L(int id, int year, decimal amount) => new(id, year, amount);

    [Fact]
    public void Tax_year_2026_uses_the_old_five_year_rule_without_a_cap()
    {
        // 2020 loss expired after 2025; 2021 loss is in its fifth year. Profit 10000: whole 2021 loss (3000) and 2022 loss (4000).
        var r = TaxLossCalculator.Calculate(2026, 10000m, [L(1, 2020, 5000m), L(2, 2021, 3000m), L(3, 2022, 4000m)]);
        Assert.Equal((7000m, 10000m, 7000m, 3000m), (r.AvailableLosses, r.DeductionLimit, r.Deducted, r.TaxableProfit));
        Assert.Equal([2021, 2022], r.Usages.Select(u => u.OriginYear));
    }

    [Fact]
    public void From_2027_the_deduction_is_capped_at_70_percent_and_applied_oldest_first()
    {
        // Profit 10000 -> limit 7000. Losses 2021: 3000, 2023: 5000, 2025: 4000 (12000 available). FIFO: 3000 + 4000 of 2023.
        var r = TaxLossCalculator.Calculate(2027, 10000m, [L(3, 2025, 4000m), L(1, 2021, 3000m), L(2, 2023, 5000m)]);
        Assert.Equal((12000m, 7000m, 7000m, 3000m), (r.AvailableLosses, r.DeductionLimit, r.Deducted, r.TaxableProfit));
        Assert.Equal([(2021, 3000m), (2023, 4000m)], r.Usages.Select(u => (u.OriginYear, u.Amount)));
        // A loss smaller than 70% of the profit is deducted in full: 2000 of a 10000 profit.
        var small = TaxLossCalculator.Calculate(2027, 10000m, [L(1, 2026, 2000m)]);
        Assert.Equal((2000m, 8000m), (small.Deducted, small.TaxableProfit));
        // 70% of 333.33 = 233.331 -> 233.33.
        Assert.Equal(233.33m, TaxLossCalculator.Calculate(2028, 333.33m, [L(1, 2027, 1000m)]).Deducted);
    }

    [Theory]
    [InlineData(2021, 2031, true)]  // valid at 31.12.2026 -> 10 years from 2022 (§ 48)
    [InlineData(2021, 2032, false)]
    [InlineData(2020, 2027, false)] // expired under the five-year rule before 31.12.2026
    [InlineData(2026, 2036, true)]
    [InlineData(2027, 2037, true)]  // new loss: 10 years
    [InlineData(2027, 2038, false)]
    [InlineData(2027, 2027, false)] // not deductible in its own year
    public void Ten_year_window_and_transitional_rule(int origin, int taxYear, bool eligible)
    {
        Assert.Equal(eligible, TaxLossCalculator.IsEligibleForYear(taxYear, origin));
    }
}
