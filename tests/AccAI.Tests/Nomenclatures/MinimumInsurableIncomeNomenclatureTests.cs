using System.Globalization;
using AccAI.Core.Entities;
using AccAI.Core.Nomenclatures;
using AccAI.Core.Payroll;

namespace AccAI.Tests.Nomenclatures;

/// <summary>
/// Minimum insurable income (МОД) from Appendices 1 and 1A to the 2026 State Social Security Budget Act (ДВ, бр. 68 от
/// 28.07.2026). Expected amounts are the official ones, read from the Gazette page in docs/official-sources.
/// </summary>
public class MinimumInsurableIncomeNomenclatureTests
{
    private static MinimumIncomeTable Appendix1 => NomenclatureCatalog.MinimumIncomeTableFor(new DateOnly(2026, 7, 31))!;
    private static MinimumIncomeTable Appendix1A => NomenclatureCatalog.MinimumIncomeTableFor(new DateOnly(2026, 8, 1))!;

    [Fact]
    public void Both_appendices_are_loaded_in_full_with_their_periods_and_source()
    {
        Assert.Equal("Приложение № 1", Appendix1.Info.Appendix);
        Assert.Equal("чл. 9, т. 1", Appendix1.Info.Article);
        Assert.Equal((new DateOnly(2026, 1, 1), new DateOnly(2026, 7, 31)), (Appendix1.Info.ValidFrom, Appendix1.Info.ValidTo));
        Assert.Equal("Приложение № 1А", Appendix1A.Info.Appendix);
        Assert.Equal("чл. 9, т. 2", Appendix1A.Info.Article);
        Assert.Equal((new DateOnly(2026, 8, 1), new DateOnly(2026, 12, 31)), (Appendix1A.Info.ValidFrom, Appendix1A.Info.ValidTo));
        Assert.Equal(86, Appendix1.Rows.Count);
        Assert.Equal(86, Appendix1A.Rows.Count);
        Assert.All(new[] { Appendix1, Appendix1A }, t =>
        {
            Assert.Equal("EUR", t.Info.Unit);
            Assert.Equal("https://dv.parliament.bg/DVWeb/showMaterialDV.jsp?idMat=244982", t.Info.SourceUrl);
            Assert.Equal(OfficialSources.Sha256Of(OfficialSources.Zbdoo2026), t.Info.OriginalSha256);
            Assert.Equal(Enumerable.Range(1, 86), t.Rows.Select(r => r.Row));
        });
        Assert.Equal("e044a78ca4dc9e8b71306f9f5548542c01e41f342c376a4631c3499ec7524fa8", Appendix1.Info.OriginalSha256);
    }

    [Theory]
    [InlineData("Приложение № 1 към чл. 9, т. 1", "2026-07-31")]
    [InlineData("Приложение № 1А към чл. 9, т. 2", "2026-08-01")]
    public void Every_row_and_amount_matches_the_Gazette_text(string heading, string date)
    {
        var table = NomenclatureCatalog.MinimumIncomeTableFor(DateOnly.Parse(date, CultureInfo.InvariantCulture))!;
        var official = OfficialSources.GazetteTableAfter(OfficialSources.Zbdoo2026, heading).Skip(2).ToList();
        Assert.Equal(official.Count, table.Rows.Count);
        foreach (var (cells, row) in official.Zip(table.Rows))
        {
            Assert.Equal(int.Parse(cells[0]), row.Row);
            Assert.Equal(cells[2], row.KidText);
            Assert.Equal(cells[3], row.Name);
            for (var g = 0; g < 9; g++)
                Assert.Equal(cells[4 + g].Length == 0 ? null : decimal.Parse(cells[4 + g].Replace(',', '.'), CultureInfo.InvariantCulture), row.Amounts[g]);
        }
    }

    // Activity 69.20, row 70: one value per group in each appendix.
    [Theory]
    [InlineData("2026-07-31", 1, 550.66)]
    [InlineData("2026-07-31", 2, 550.66)]
    [InlineData("2026-08-01", 1, 936.00)]
    [InlineData("2026-08-01", 2, 826.00)]
    [InlineData("2026-08-01", 3, 771.00)]
    [InlineData("2026-08-01", 4, 716.00)]
    [InlineData("2026-08-01", 5, 620.20)]
    [InlineData("2026-08-01", 6, 620.20)]
    [InlineData("2026-08-01", 7, 661.00)]
    [InlineData("2026-08-01", 8, 661.00)]
    [InlineData("2026-08-01", 9, 620.20)]
    [InlineData("2026-12-31", 2, 826.00)]
    public void Each_qualification_group_has_its_official_amount(string date, int group, double expected)
    {
        var t = NomenclatureCatalog.MinimumIncomeTableFor(DateOnly.Parse(date, CultureInfo.InvariantCulture))!;
        var r = t.Resolve("69.20", group, MinimumIncomePersonnel.None, 70);
        Assert.True(r.Success, r.Error);
        Assert.Equal(70, r.Row!.Row);
        Assert.Equal((decimal)expected, r.Amount);
    }

    [Theory]
    // Activities with their own thresholds (group 1 and 2), before and after 01.08.2026.
    [InlineData("10.11", 1, 13, 759.78, 1292.00)]
    [InlineData("10.12", 1, 14, 626.84, 1066.00)]
    [InlineData("10.61", 1, 18, 637.58, 1084.00)]
    [InlineData("19.20", 1, 33, 901.41, 1532.00)]
    [InlineData("19.20", 2, 33, 669.79, 1005.00)]
    [InlineData("47.11", 1, 58, 664.17, 1129.00)]
    [InlineData("47.73", 1, 59, 550.66, 936.00)]
    [InlineData("55.10", 1, 61, 647.30, 1100.00)]
    [InlineData("56.11", 2, 61, 557.31, 836.00)]
    [InlineData("51.10", 2, 65, 563.95, 846.00)]
    [InlineData("64.19", 1, 69, 812.44, 1381.00)]
    public void Activities_with_different_thresholds(string kid, int group, int row, double july, double august)
    {
        var a = Appendix1.Resolve(kid, group, MinimumIncomePersonnel.None, null);
        var b = Appendix1A.Resolve(kid, group, MinimumIncomePersonnel.None, null);
        Assert.True(a.Success, a.Error);
        Assert.True(b.Success, b.Error);
        Assert.Equal((row, row), (a.Row!.Row, b.Row!.Row));
        Assert.Equal(((decimal)july, (decimal)august), (a.Amount!.Value, b.Amount!.Value));
    }

    [Fact]
    public void Excluded_sub_codes_go_to_their_own_row()
    {
        // "10.1 без 10.12" – poultry meat is row 14, other meat row 13.
        Assert.Equal(14, Appendix1A.Resolve("10.12", 1, MinimumIncomePersonnel.None, null).Row!.Row);
        Assert.Equal(13, Appendix1A.Resolve("10.13", 1, MinimumIncomePersonnel.None, null).Row!.Row);
        // "01 без 1.48" – the Gazette writes 1.48 for 01.48 (other animals), row 3.
        Assert.Equal(3, Appendix1A.Resolve("01.48", 1, MinimumIncomePersonnel.None, null).Row!.Row);
        Assert.Equal(1, Appendix1A.Resolve("01.11", 1, MinimumIncomePersonnel.None, null).Row!.Row);
    }

    [Fact]
    public void Special_rows_for_hospital_and_health_staff_need_the_personnel_category()
    {
        // Hospitals (86.10): head of clinic row 84 (group 1 only), nurses etc. row 85 (groups 1–3), others row 76.
        Assert.Equal((84, 959m), Pick(Appendix1A.Resolve("86.10", 1, MinimumIncomePersonnel.HospitalHeadOfClinic, 76)));
        Assert.Equal((85, 826m), Pick(Appendix1A.Resolve("86.10", 2, MinimumIncomePersonnel.HealthCareStaff, 76)));
        Assert.Equal((76, 1161m), Pick(Appendix1A.Resolve("86.10", 1, MinimumIncomePersonnel.None, 76)));
        Assert.Equal((76, 683.09m), Pick(Appendix1.Resolve("86.10", 1, MinimumIncomePersonnel.None, 76)));
        Assert.Equal((84, 563.95m), Pick(Appendix1.Resolve("86.10", 1, MinimumIncomePersonnel.HospitalHeadOfClinic, 76)));
        // Other human health (86.2x): nurses row 83, others row 75.
        Assert.Equal(83, Appendix1A.Resolve("86.21", 2, MinimumIncomePersonnel.HealthCareStaff, null).Row!.Row);
        Assert.Equal(75, Appendix1A.Resolve("86.21", 2, MinimumIncomePersonnel.None, null).Row!.Row);
        // Head of clinic in group 2 has no amount in row 84: blank cell, never a default.
        var blank = Appendix1A.Resolve("86.10", 2, MinimumIncomePersonnel.HospitalHeadOfClinic, 76);
        Assert.Equal(MinimumIncomeFailure.BlankCell, blank.Failure);
        Assert.Null(blank.Amount);
    }

    [Fact]
    public void Professional_footballer_and_religious_organisations_have_only_some_columns()
    {
        Assert.Equal((81, 771m), Pick(Appendix1A.Resolve("93.12", 3, MinimumIncomePersonnel.ProfessionalFootballer, 78)));
        Assert.Equal(MinimumIncomeFailure.BlankCell, Appendix1A.Resolve("93.12", 2, MinimumIncomePersonnel.ProfessionalFootballer, 78).Failure);
        Assert.Equal((78, 826m), Pick(Appendix1A.Resolve("93.12", 2, MinimumIncomePersonnel.None, 78)));
        Assert.Equal((86, 826m), Pick(Appendix1A.Resolve("94.91", 2, MinimumIncomePersonnel.None, 86)));
        Assert.Equal(MinimumIncomeFailure.BlankCell, Appendix1A.Resolve("94.91", 1, MinimumIncomePersonnel.None, 86).Failure);
    }

    [Fact]
    public void Activity_conditions_are_met_only_by_the_declared_row()
    {
        // 52.xx: railway (row 62) or other (row 66) – same amounts in 2026, but the declared row decides.
        Assert.Equal(62, Appendix1A.Resolve("52.21", 1, MinimumIncomePersonnel.None, 62).Row!.Row);
        Assert.Equal(66, Appendix1A.Resolve("52.21", 1, MinimumIncomePersonnel.None, 66).Row!.Row);
        Assert.Equal(66, Appendix1A.Resolve("52.21", 1, MinimumIncomePersonnel.None, null).Row!.Row);
        // 35.40 brokers: electricity row 49 (936) or gas row 50 (1270). Without the declared row there is no amount.
        Assert.Equal((49, 936m), Pick(Appendix1A.Resolve("35.40", 1, MinimumIncomePersonnel.None, 49)));
        Assert.Equal((50, 1270m), Pick(Appendix1A.Resolve("35.40", 1, MinimumIncomePersonnel.None, 50)));
        Assert.Equal(MinimumIncomeFailure.ConditionNotDeclared, Appendix1A.Resolve("35.40", 1, MinimumIncomePersonnel.None, null).Failure);
        // Централен кооперативен съюз (row 82) has no КИД and applies only when declared.
        Assert.Equal(82, Appendix1A.Resolve("47.11", 1, MinimumIncomePersonnel.None, 82).Row!.Row);
        Assert.Equal(58, Appendix1A.Resolve("47.11", 1, MinimumIncomePersonnel.None, null).Row!.Row);
    }

    [Fact]
    public void A_declared_row_that_does_not_cover_the_activity_is_refused()
    {
        var r = Appendix1A.Resolve("69.20", 2, MinimumIncomePersonnel.None, 61);
        Assert.Equal(MinimumIncomeFailure.MainActivityRowNotForActivity, r.Failure);
        Assert.Contains("70", r.Error);
    }

    [Theory]
    [InlineData("04.00")] // no such division in the appendix
    [InlineData("00.00")]
    [InlineData("")]
    public void An_unknown_activity_gets_no_amount(string kid)
    {
        var r = Appendix1A.Resolve(kid, 2, MinimumIncomePersonnel.None, null);
        Assert.False(r.Success);
        Assert.Null(r.Amount);
    }

    [Fact]
    public void There_is_no_table_for_2027_or_2025()
    {
        Assert.Null(NomenclatureCatalog.MinimumIncomeTableFor(new DateOnly(2027, 1, 1)));
        Assert.Null(NomenclatureCatalog.MinimumIncomeTableFor(new DateOnly(2025, 12, 31)));
        Assert.NotNull(NomenclatureCatalog.MinimumIncomeTableFor(new DateOnly(2026, 12, 31)));
    }

    [Theory]
    // Note 1: proportional to the statutory working time and to the working days of the month, applied once.
    [InlineData(826.00, 8, 21, 21, 826.00)]
    [InlineData(826.00, 4, 21, 21, 413.00)]
    [InlineData(826.00, 8, 10, 21, 393.333333)]
    [InlineData(826.00, 4, 10, 21, 196.666667)]
    [InlineData(826.00, 8, 0, 21, 0)]
    public void Part_time_and_part_month_proration(double monthly, int hours, int days, int workingDays, double expected)
    {
        var v = PayrollCalculator.MinimumInsurableIncomeForMonth((decimal)monthly, hours, days, workingDays);
        Assert.Equal((decimal)expected, decimal.Round(v, 6));
    }

    private static (int, decimal) Pick(MinimumIncomeResolution r)
    {
        Assert.True(r.Success, r.Error);
        return (r.Row!.Row, r.Amount!.Value);
    }
}
