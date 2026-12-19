using System.Text.Json;
using AccAI.Core.Entities;
using AccAI.Core.Nomenclatures;
using AccAI.Core.Payroll;
using AccAI.Data.Regulatory;
using AccAI.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Tests.Nomenclatures;

/// <summary>
/// The payroll from valid codes to the declaration: КИД of the company, НКПД of the employee, qualification group,
/// МОД, ТЗПБ, insurable income, contributions, Декларация образец 1 and the stored normative basis.
/// September 2026: 20 working days (07.09 and 22.09 are holidays). Rates 2026: employee 13.78%, ТЗПБ for 69 = 0.4%.
/// </summary>
public class PayrollNomenclatureIntegrationTests
{
    private const int Year = 2026, Month = 9;
    private static readonly DateOnly MonthEnd = new(2026, 9, 30);

    [Fact]
    public async Task Valid_codes_give_the_exact_payslip_declaration_and_normative_basis()
    {
        await using var t = await TestDb.CreateAsync();
        Assert.Equal(PayrollFixtures.Activity, t.Company.ActivityCode);
        Assert.Equal(PayrollFixtures.ActivityRow, t.Company.MainActivityNumber);
        var svc = new PayrollService(t.Db, t.Ledger);
        var e = await svc.SaveEmployeeAsync(PayrollFixtures.Employee(t.Company.Id, salary: 2000m));

        var run = await svc.CalculateAsync(t.Company.Id, Year, Month);
        var p = run.Payslips.Single();
        Assert.Equal(20, p.WorkingDays);
        Assert.Equal(("69.20", PayrollFixtures.Accountant, 2), (p.ActivityCode, p.NkpdCode, p.QualificationGroup));
        Assert.Equal((826m, 70), (p.MinimumInsurableIncome, p.MinimumInsurableIncomeRow));
        Assert.False(p.MinimumInsurableIncomeManual);
        Assert.Equal(0.4m, p.AccidentRate);
        Assert.False(p.AccidentRateManual);
        Assert.Contains("Приложение № 1А", p.MinimumInsurableIncomeSource);
        Assert.Contains("ред 70", p.MinimumInsurableIncomeSource);
        Assert.Contains("Приложение № 2А", p.AccidentRateSource);

        // Gross 2000 is between the МОД 826 and the maximum 2300: insurable 2000.
        Assert.Equal(2000m, p.InsurableIncome);
        Assert.Equal((131.60m, 44.00m, 28.00m, 8.00m, 64.00m), (p.EePension, p.EeUpf, p.EeSickness, p.EeUnemployment, p.EeHealth));
        Assert.Equal(8.00m, p.ErAccident);
        Assert.Equal((172.44m, 1551.96m), (p.IncomeTax, p.Net));

        // The stored basis names every dataset and the row of each value.
        using (var basis = JsonDocument.Parse(run.RegulatoryBasis!))
        {
            var n = basis.RootElement.GetProperty("nomenclature");
            var kinds = n.GetProperty("datasets").EnumerateArray().Select(d => d.GetProperty("kind").GetString()).ToList();
            Assert.Contains(NomenclatureCatalog.KidKind, kinds);
            Assert.Contains(NomenclatureCatalog.NkpdKind, kinds);
            Assert.Contains(NomenclatureCatalog.ZbdooKind, kinds);
            var emp = n.GetProperty("employees").EnumerateArray().Single();
            Assert.Equal("69.20", emp.GetProperty("kid").GetString());
            Assert.Equal(PayrollFixtures.Accountant, emp.GetProperty("nkpd").GetString());
            Assert.Equal(2, emp.GetProperty("group").GetInt32());
            Assert.Equal(826m, emp.GetProperty("minimumInsurableIncome").GetDecimal());
            Assert.Equal(70, emp.GetProperty("minimumInsurableIncomeRow").GetInt32());
            Assert.Equal(0.4m, emp.GetProperty("accidentRate").GetDecimal());
        }

        // Декларация образец 1: group (т. 12.1), КИД (т. 12.2), row of the main activity (т. 12.3), ТЗПБ %.
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        var d1 = await svc.D1FileAsync(t.Company.Id, Year, Month);
        var f = System.Text.Encoding.GetEncoding(1251).GetString(d1, 0, d1.Length - 1).TrimEnd('\r', '\n').Split(',');
        Assert.Equal("2", f[27]);
        Assert.Equal("\"6920\"", f[28]);
        Assert.Equal("70", f[29]);
        Assert.Equal("2000.00", f[33]);
        Assert.Equal("0.40", f[38]);
        var rows = await svc.D1Async(t.Company.Id, Year, Month);
        Assert.Equal(PayrollFixtures.Accountant, rows.Single().Nkpd);
        Assert.Equal(8.00m, rows.Single().Accident);
    }

    [Theory]
    // Part-time, 4 hours, full-time salary 700 → gross 350; МОД 826 × 4/8 = 413.
    [InlineData(4, null, null, 350.00, 413.00)]
    // Full time 8 hours: gross 700 < МОД 826 → 826.
    [InlineData(8, null, null, 700.00, 826.00)]
    // Starts 16.09: 10 of 20 working days → gross 350, МОД 826 × 10/20 = 413.
    [InlineData(8, "2026-09-16", null, 350.00, 413.00)]
    // Ends 15.09: 10 of 20 working days.
    [InlineData(8, null, "2026-09-15", 350.00, 413.00)]
    // Part-time and part-month together, prorated once for hours and once for days: 826 × 4/8 × 10/20 = 206.50.
    [InlineData(4, "2026-09-16", null, 175.00, 206.50)]
    public void Minimum_insurable_income_for_part_time_and_part_month(int hours, string? start, string? end, double gross, double insurable)
    {
        var e = PayrollFixtures.Employee(salary: 700m, hours: hours);
        if (start is not null) e.StartDate = DateOnly.Parse(start);
        if (end is not null) e.EndDate = DateOnly.Parse(end);
        var p = PayrollCalculator.Calculate(e, PayrollFixtures.Company(), Year, Month, []);
        Assert.Equal((decimal)gross, p.Gross);
        Assert.Equal((decimal)insurable, p.InsurableIncome);
    }

    [Fact]
    public void Absences_reduce_the_insured_days_of_the_minimum()
    {
        // September 2026 has 20 working days (7.09 replaces Sunday 6.09, and 22.09 is a holiday). Sick 14–18.09: employer
        // pays 14 and 15 (70%), НОИ 16–18. Insured days 15 worked + 2 employer sick = 17 of 20.
        var sick = new Absence { Type = AbsenceType.SickLeave, From = new DateOnly(2026, 9, 14), To = new DateOnly(2026, 9, 18) };
        var p = PayrollCalculator.Calculate(PayrollFixtures.Employee(salary: 700m), PayrollFixtures.Company(), Year, Month, [sick]);
        Assert.Equal((15, 2, 3), (p.DaysWorked, p.SickDaysEmployer, p.SickDaysNoi));
        Assert.Equal(574m, p.Gross);              // 35 × 15 + 35 × 2 × 70%
        Assert.Equal(702.10m, p.InsurableIncome); // 826 × 17/20, once – not prorated again for the sick days

        // Paid leave is insured; unpaid leave is not: 2 days unpaid → 826 × 18/20 = 743.40.
        var unpaid = new Absence { Type = AbsenceType.UnpaidLeave, From = new DateOnly(2026, 9, 28), To = new DateOnly(2026, 9, 29) };
        var leave = new Absence { Type = AbsenceType.PaidLeave, From = new DateOnly(2026, 9, 1), To = new DateOnly(2026, 9, 2) };
        var q = PayrollCalculator.Calculate(PayrollFixtures.Employee(salary: 700m), PayrollFixtures.Company(), Year, Month, [unpaid, leave]);
        Assert.Equal((16, 2, 2), (q.DaysWorked, q.PaidLeaveDays, q.UnpaidDays));
        Assert.Equal(743.40m, q.InsurableIncome);
    }

    [Theory]
    [InlineData("5510", "61", "11207023", 1100.00, 0.5)] // hotel manager, group 1
    [InlineData("6920", "70", "96220001", 620.20, 0.4)]  // general worker, group 9
    [InlineData("1920", "33", "24116004", 1005.00, 1.1)] // refinery specialist, group 2
    public void Different_activities_and_groups(string activity, string row, string nkpd, double mod, double rate)
    {
        var basis = PayrollNormative.Resolve(PayrollFixtures.Company(activity, row), PayrollFixtures.Employee(nkpd: nkpd), MonthEnd);
        Assert.Equal((decimal)mod, basis.MinimumInsurableIncome);
        Assert.Equal((decimal)rate, basis.AccidentRate);
        var p = PayrollCalculator.Calculate(PayrollFixtures.Employee(nkpd: nkpd, salary: 700m), PayrollFixtures.Company(activity, row), Year, Month, []);
        Assert.Equal(Math.Max(700m, (decimal)mod), p.InsurableIncome);
        Assert.Equal(decimal.Round(p.InsurableIncome * (decimal)rate / 100m, 2, MidpointRounding.AwayFromZero), p.ErAccident);
    }

    [Fact]
    public async Task A_wrong_code_a_missing_table_or_an_unsupported_period_stops_the_payroll()
    {
        await using var t = await TestDb.CreateAsync();
        var svc = new PayrollService(t.Db, t.Ledger);
        var e = await svc.SaveEmployeeAsync(PayrollFixtures.Employee(t.Company.Id));

        // Each step writes straight to the database (as data from before this version would be) and calculates in a new context.
        async Task<ValidationFailedException> Refused(string sql, int year, int month)
        {
            await using var c = t.NewContext();
            await c.Database.ExecuteSqlRawAsync(sql);
            var s = new PayrollService(c, new LedgerService(c));
            return await Assert.ThrowsAsync<ValidationFailedException>(() => s.CalculateAsync(t.Company.Id, year, month));
        }

        // An НКПД code written before the official list was enforced (not in the list).
        var ex = await Refused($"UPDATE \"Employees\" SET \"NkpdCode\" = '24112001' WHERE \"Id\" = {e.Id}", Year, Month);
        Assert.Contains(ex.Errors, m => m.Contains("24112001"));
        // An unknown КИД of the company.
        ex = await Refused($"UPDATE \"Employees\" SET \"NkpdCode\" = '24116004' WHERE \"Id\" = {e.Id}; UPDATE \"Companies\" SET \"ActivityCode\" = '6299' WHERE \"Id\" = {t.Company.Id}", Year, Month);
        Assert.Contains(ex.Errors, m => m.Contains("62.99"));
        // 2027: no promulgated social security budget, so no МОД and ТЗПБ tables.
        ex = await Refused($"UPDATE \"Companies\" SET \"ActivityCode\" = '6920' WHERE \"Id\" = {t.Company.Id}", 2027, 1);
        Assert.Contains(ex.Errors, m => m.Contains("01.2027"));
        Assert.Contains(ex.Errors, m => m.Contains("ТЗПБ"));
        Assert.Contains(ex.Errors, m => m.Contains("минималните осигурителни доходи"));
        await using var check = t.NewContext();
        Assert.False(await check.PayrollRuns.AnyAsync());
    }

    [Fact]
    public void Unknown_NKPD_and_missing_row_are_refused_by_the_calculator()
    {
        var company = PayrollFixtures.Company();
        Assert.Throws<RegulatoryDataMissingException>(() => PayrollCalculator.Calculate(PayrollFixtures.Employee(nkpd: "24119999"), company, Year, Month, []));
        Assert.Throws<RegulatoryDataMissingException>(() => PayrollCalculator.Calculate(PayrollFixtures.Employee(nkpd: ""), company, Year, Month, []));
        // A row that does not cover the activity is still refused.
        var wrongRow = PayrollFixtures.Company("6920", "1");
        var ex = Assert.Throws<RegulatoryDataMissingException>(() => PayrollCalculator.Calculate(PayrollFixtures.Employee(), wrongRow, Year, Month, []));
        Assert.Contains("не е ред за КИД 69.20", ex.Message);
        // Changed with the 2026 normative audit: religious organisation (94.91, row 86) has an amount only for group 2; for
        // a group 1 manager the appendix determines no МОД, so КСО, чл. 6, ал. 3 makes the minimum wage the floor.
        var church = PayrollFixtures.Company("9491", "86");
        var slip = PayrollCalculator.Calculate(PayrollFixtures.Employee(nkpd: "11207023"), church, Year, Month, []);
        Assert.Equal(620.20m, slip.MinimumInsurableIncome);
        Assert.Contains("чл. 6, ал. 3 КСО", slip.MinimumInsurableIncomeSource);
    }

    [Fact]
    public async Task A_group_without_a_minimum_income_in_the_appendix_is_insured_on_at_least_the_minimum_wage()
    {
        // Changed with the 2026 normative audit. Row 86 of Appendix 1A (94.91 religious organisations) sets a МОД only for
        // group 2. A typed МОД used to fill the blank cell; now КСО, чл. 6, ал. 3 applies ("за лицата, за които не е
        // определен минимален осигурителен доход – минималната месечна работна заплата") and a typed value is refused.
        await using var t = await TestDb.CreateAsync();
        var church = KidNomenclatureTests.Copy(t.Company);
        church.ActivityCode = "9491";
        church.MainActivityNumber = "86";
        await new CompanyService(t.Db).UpdateAsync(church, MonthEnd);
        var svc = new PayrollService(t.Db, t.Ledger);
        var e = PayrollFixtures.Employee(t.Company.Id, nkpd: "11207023");
        e.MinimumInsurableIncomeOverride = 936m;
        e.MinimumInsurableIncomeSource = "само бележка";
        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => svc.SaveEmployeeAsync(e, MonthEnd));
        Assert.Contains(ex.Errors, m => m.Contains("закон"));
        Assert.Contains(ex.Errors, m => m.Contains("реда"));

        e.MinimumInsurableIncomeLaw = "Закон за бюджета на държавното обществено осигуряване за 2026 г.";
        e.MinimumInsurableIncomeAppendix = "Приложение № 1А";
        e.MinimumInsurableIncomeRow = 86;
        e.MinimumInsurableIncomeActivityCode = "94.91";
        e.MinimumInsurableIncomeGroup = 1;
        ex = await Assert.ThrowsAsync<ValidationFailedException>(() => svc.SaveEmployeeAsync(e, MonthEnd));
        Assert.Contains(ex.Errors, m => m.Contains("няма стойност за група 1") && m.Contains("не попълва празна клетка"));

        e.MinimumInsurableIncomeOverride = null;
        await svc.SaveEmployeeAsync(e, MonthEnd);
        var run = await svc.CalculateAsync(t.Company.Id, Year, Month);
        var p = run.Payslips.Single();
        Assert.False(p.MinimumInsurableIncomeManual);
        Assert.Equal(620.20m, p.MinimumInsurableIncome); // МРЗ 2026
        Assert.Equal(86, p.MinimumInsurableIncomeRow);
        Assert.Contains("чл. 6, ал. 3 КСО", p.MinimumInsurableIncomeSource);
        Assert.Contains(PayrollService.BasisWarnings(run), w => w.Contains("не определя МОД за група 1"));
        Assert.Equal(2000m, p.InsurableIncome);
    }

    [Fact]
    public async Task A_shipped_dataset_that_is_not_approved_blocks_the_payroll()
    {
        await using var t = await TestDb.CreateAsync();
        var nomenclatures = new NomenclatureService(t.Db);
        await nomenclatures.SyncAsync();
        Assert.Empty(await nomenclatures.PayrollBlockersAsync(MonthEnd));
        var rows = await nomenclatures.ListAsync();
        Assert.All(rows, r => Assert.Equal(NomenclatureDatasetStatus.Active, r.Status));
        Assert.All(rows, r => Assert.Equal(NomenclatureService.BaselineActor, r.ApprovedBy));

        var nkpd = rows.Single(r => r.Kind == NomenclatureCatalog.NkpdKind);
        await nomenclatures.RejectAsync(nkpd.Id, "проверител", "Тест: файлът не съвпада с източника");
        var blockers = await nomenclatures.PayrollBlockersAsync(MonthEnd);
        Assert.Contains(blockers, b => b.Contains("НКПД-2011") && b.Contains("не е одобрен"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => nomenclatures.ApproveAsync(nkpd.Id, "проверител", confirmedOriginalHash: false));
        await nomenclatures.ApproveAsync(nkpd.Id, "проверител", confirmedOriginalHash: true);
        Assert.Empty(await nomenclatures.PayrollBlockersAsync(MonthEnd));
        Assert.Contains(await t.Db.RegulatoryJournal.ToListAsync(), j => j.Action == "NomenclatureDatasetApproved");
    }
}
