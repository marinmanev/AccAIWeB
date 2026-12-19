using System.Globalization;
using AccAI.Core.Nomenclatures;
using AccAI.Core.Payroll;

namespace AccAI.Tests.Nomenclatures;

/// <summary>ТЗПБ rates from Appendices 2 and 2A (чл. 14 ЗБДОО 2026), compared row by row with the Gazette text.</summary>
public class TzpbNomenclatureTests
{
    private static AccidentRateTable Appendix2 => NomenclatureCatalog.AccidentRateTableFor(new DateOnly(2026, 7, 31))!;
    private static AccidentRateTable Appendix2A => NomenclatureCatalog.AccidentRateTableFor(new DateOnly(2026, 8, 1))!;

    [Theory]
    [InlineData("Приложение № 2 към чл. 14, т. 1", "2026-01-01")]
    [InlineData("Приложение № 2А към чл. 14, т. 2", "2026-12-31")]
    public void Every_official_code_and_rate_is_loaded(string heading, string date)
    {
        var table = NomenclatureCatalog.AccidentRateTableFor(DateOnly.Parse(date, CultureInfo.InvariantCulture))!;
        var official = OfficialSources.GazetteTableAfter(OfficialSources.Zbdoo2026, heading).Skip(2).ToList();
        Assert.Equal(87, official.Count);
        Assert.Equal(official.Count, table.Rows.Count);
        foreach (var cells in official)
        {
            var r = table.Resolve(cells[0] + ".00");
            Assert.True(r.Success, r.Error);
            Assert.Equal(cells[1], r.Row!.Name);
            Assert.Equal(decimal.Parse(cells[2].Replace(',', '.'), CultureInfo.InvariantCulture), r.Rate);
        }
        Assert.Equal(table.Rows.Count, table.Rows.Select(r => r.Code).Distinct().Count());
    }

    [Fact]
    public void Periods_and_sources()
    {
        Assert.Equal(("Приложение № 2", "чл. 14, т. 1"), (Appendix2.Info.Appendix, Appendix2.Info.Article));
        Assert.Equal((new DateOnly(2026, 1, 1), new DateOnly(2026, 7, 31)), (Appendix2.Info.ValidFrom, Appendix2.Info.ValidTo));
        Assert.Equal(("Приложение № 2А", "чл. 14, т. 2"), (Appendix2A.Info.Appendix, Appendix2A.Info.Article));
        Assert.Equal((new DateOnly(2026, 8, 1), new DateOnly(2026, 12, 31)), (Appendix2A.Info.ValidFrom, Appendix2A.Info.ValidTo));
        Assert.Equal("%", Appendix2.Info.Unit);
        Assert.Equal(Appendix2.Rows.Select(r => r.Code).Order(), Appendix2A.Rows.Select(r => r.Code).Order());
    }

    [Theory]
    // The divisions whose rate changes on 01.08.2026.
    [InlineData("10.11", 0.7, 0.9)]
    [InlineData("19.20", 0.9, 1.1)]
    [InlineData("59.11", 0.4, 0.5)]
    [InlineData("71.11", 0.7, 0.5)]
    [InlineData("82.11", 0.4, 0.5)]
    [InlineData("93.12", 0.5, 0.7)]
    [InlineData("99.00", 0.5, 0.4)]
    // Unchanged.
    [InlineData("69.20", 0.4, 0.4)]
    [InlineData("02.10", 1.1, 1.1)]
    [InlineData("01.11", 0.9, 0.9)]
    public void The_rate_changes_on_1_August_2026(string kid, double july, double august)
    {
        Assert.Equal((decimal)july, Rate(new DateOnly(2026, 7, 31), kid));
        Assert.Equal((decimal)august, Rate(new DateOnly(2026, 8, 1), kid));
    }

    [Fact]
    public void Every_distinct_rate_of_the_tables_occurs()
    {
        decimal[] expected = [0.4m, 0.5m, 0.7m, 0.9m, 1.1m];
        Assert.Equal(expected, Appendix2.Rates.Order());
        Assert.Equal(expected, Appendix2A.Rates.Order());
        foreach (var rate in expected)
        {
            Assert.Contains(Appendix2.Rows, r => r.Rate == rate);
            Assert.Contains(Appendix2A.Rows, r => r.Rate == rate);
        }
    }

    [Theory]
    [InlineData("04.00")]
    [InlineData("34.00")]
    [InlineData("")]
    public void An_unknown_activity_has_no_rate(string kid)
    {
        var r = Appendix2A.Resolve(kid);
        Assert.False(r.Success);
        Assert.Null(r.Rate);
    }

    [Fact]
    public void No_rate_from_another_period_or_an_unsupported_year()
    {
        Assert.Null(NomenclatureCatalog.AccidentRateTableFor(new DateOnly(2027, 1, 1)));
        Assert.Null(NomenclatureCatalog.AccidentRateTableFor(new DateOnly(2025, 12, 31)));
        var company = PayrollFixtures.Company();
        var (basis, errors) = PayrollNormative.TryResolve(company, PayrollFixtures.Employee(), new DateOnly(2027, 1, 31));
        Assert.Null(basis);
        Assert.Contains(errors, e => e.Contains("ТЗПБ") && e.Contains("01.2027"));
    }

    // Changed with the 2026 normative audit: КСО, чл. 6, ал. 1, т. 7 and ЗБДОО 2026, чл. 14 set the rate by main economic
    // activity only, so a rate of another division (or no division) is refused even with a reason and a basis.
    [Theory]
    [InlineData(0.6)]   // inside the old 0.4–1.1 range but not an official rate
    [InlineData(1.2)]
    [InlineData(0.0)]
    [InlineData(0.7)]   // an official rate of the same period, but of another division
    public void A_manual_rate_that_is_not_the_rate_of_the_company_division_is_refused(double rate)
    {
        var company = PayrollFixtures.Company();
        company.AccidentRateIsManual = true;
        company.AccidentRate = (decimal)rate;
        company.AccidentRateManualReason = "Тест";
        company.AccidentRateManualBasis = "ЗБДОО 2026, чл. 14, т. 2, Приложение № 2А";
        var (basis, errors) = PayrollNormative.TryResolve(company, PayrollFixtures.Employee(), new DateOnly(2026, 9, 30));
        Assert.Null(basis);
        Assert.Contains(errors, e => e.Contains("раздел 69") && e.Contains("чл. 6, ал. 1, т. 7 КСО") && e.Contains("се различава"));
    }

    [Fact]
    public void A_manual_confirmation_equal_to_the_official_rate_is_used_as_the_official_rate_with_a_warning()
    {
        var company = PayrollFixtures.Company();
        company.AccidentRateIsManual = true;
        company.AccidentRate = 0.4m;
        company.AccidentRateManualReason = "Потвърждение";
        company.AccidentRateManualBasis = "ЗБДОО 2026, чл. 14, т. 2, Приложение № 2А, КИД 69";
        var basis = PayrollNormative.Resolve(company, PayrollFixtures.Employee(), new DateOnly(2026, 9, 30));
        Assert.Equal(0.4m, basis.AccidentRate);
        Assert.False(basis.AccidentRateManual);
        Assert.Contains("Приложение № 2А", basis.AccidentRateSource);
        Assert.Contains(basis.Warnings, w => w.Contains("съвпада с официалната ставка") && w.Contains("раздел 69"));
    }

    [Fact]
    public void A_manual_rate_of_another_division_is_refused_even_with_reason_and_basis()
    {
        var company = PayrollFixtures.Company();
        company.AccidentRateIsManual = true;
        company.AccidentRate = 0.7m;
        var (none, errors) = PayrollNormative.TryResolve(company, PayrollFixtures.Employee(), new DateOnly(2026, 9, 30));
        Assert.Null(none);
        Assert.Contains(errors, e => e.Contains("Ръчната ставка за ТЗПБ"));

        company.AccidentRateManualReason = "Основната дейност е определена по броя заети към 31.12.";
        company.AccidentRateManualBasis = "ЗБДОО 2026, чл. 14, т. 2, Приложение № 2А, КИД 71";
        (none, errors) = PayrollNormative.TryResolve(company, PayrollFixtures.Employee(), new DateOnly(2026, 9, 30));
        Assert.Null(none);
        Assert.Contains(errors, e => e.Contains("променете КИД на фирмата"));
    }

    private static decimal Rate(DateOnly date, string kid)
    {
        var r = NomenclatureCatalog.AccidentRateTableFor(date)!.Resolve(kid);
        Assert.True(r.Success, r.Error);
        return r.Rate!.Value;
    }
}
