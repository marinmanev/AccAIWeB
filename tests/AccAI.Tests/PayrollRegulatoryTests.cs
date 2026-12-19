using AccAI.Core.Entities;
using AccAI.Core.Payroll;
using AccAI.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Tests;

/// <summary>
/// Payroll against verified normative periods. Expected amounts are worked out by hand (rounding to cents, half away
/// from zero, per contribution) and written in the comments, so a change in a rate or a rounding rule shows up here.
/// Employee rates 2026 (3rd category, born after 1959): ДОО пенсии 6.58%, УПФ 2.2%, ОЗМ 1.4%, БЗ 0.4%, ЗО 3.2% = 13.78%; ДДФЛ 10%.
/// </summary>
public class PayrollRegulatoryTests
{
    private static Company Company(string activity = Nomenclatures.PayrollFixtures.Activity, string row = Nomenclatures.PayrollFixtures.ActivityRow) =>
        new() { Id = 1, ActivityCode = activity, MainActivityNumber = row };

    private static Employee Emp(decimal salary, DateOnly? start = null, int hours = 8, string nkpd = Nomenclatures.PayrollFixtures.Accountant) => new()
    {
        FirstName = "Мария", MiddleName = "Петрова", LastName = "Георгиева", Egn = "7501020018", Position = "Счетоводител",
        StartDate = start ?? new DateOnly(2026, 1, 1), BaseSalary = salary, HoursPerDay = hours, NkpdCode = nkpd,
    };

    private static void AssertEmployeeSide(Payslip p, decimal insurable, decimal contributions, decimal tax, decimal net)
    {
        Assert.Equal(insurable, p.InsurableIncome);
        Assert.Equal(contributions, p.EmployeeContributions);
        Assert.Equal(tax, p.IncomeTax);
        Assert.Equal(net, p.Net);
    }

    [Fact]
    public void Maximum_insurable_income_is_2111_64_until_July_and_2300_from_August_2026()
    {
        var e = Emp(2500m);
        // July: base 2111.64 -> 138.95 + 46.46 + 29.56 + 8.45 + 67.57 = 290.99; tax (2500 - 290.99) x 10% = 220.90; net 1988.11.
        AssertEmployeeSide(PayrollCalculator.Calculate(e, Company(), 2026, 7, []), 2111.64m, 290.99m, 220.90m, 1988.11m);
        // August: base 2300 -> 151.34 + 50.60 + 32.20 + 9.20 + 73.60 = 316.94; tax 218.31; net 1964.75.
        AssertEmployeeSide(PayrollCalculator.Calculate(e, Company(), 2026, 8, []), 2300m, 316.94m, 218.31m, 1964.75m);
    }

    [Theory]
    [InlineData(2300.00, 2300.00)]
    [InlineData(2300.01, 2300.00)]
    [InlineData(2299.99, 2299.99)]
    public void Insurable_income_at_the_August_2026_cap_boundary(double salary, double expected)
    {
        var p = PayrollCalculator.Calculate(Emp((decimal)salary), Company(), 2026, 8, []);
        Assert.Equal((decimal)expected, p.InsurableIncome);
    }

    [Fact]
    public void Rates_are_refused_outside_the_verified_periods()
    {
        // 2027: the minimum wage is confirmed, but the 2027 social security budget is not, so nothing is calculated.
        var ex2027 = Assert.Throws<RegulatoryDataMissingException>(() => PayrollRates.For(new DateOnly(2027, 1, 31)));
        Assert.Contains("01.2027", ex2027.Message);
        Assert.Throws<RegulatoryDataMissingException>(() => PayrollRates.For(new DateOnly(2024, 12, 31)));
        Assert.Throws<RegulatoryDataMissingException>(() => PayrollCalculator.Calculate(Emp(2000m), Company(), 2027, 1, []));
        Assert.Equal(new DateOnly(2026, 12, 31), PayrollRates.For(new DateOnly(2026, 12, 31)).ValidTo);
        Assert.Equal(new DateOnly(2026, 7, 31), PayrollRates.For(new DateOnly(2026, 7, 31)).ValidTo);
        Assert.All(PayrollRates.All, r => Assert.False(string.IsNullOrWhiteSpace(r.Source)));
    }

    [Fact]
    public void Minimum_wage_by_period()
    {
        Assert.Equal(550.66m, MinimumWage.For(new DateOnly(2025, 12, 31)).Monthly);
        Assert.Equal((620.20m, (decimal?)3.74m), (MinimumWage.For(new DateOnly(2026, 1, 1)).Monthly, MinimumWage.For(new DateOnly(2026, 12, 31)).Hourly));
        Assert.Equal((660m, (decimal?)3.98m), (MinimumWage.For(new DateOnly(2027, 1, 1)).Monthly, MinimumWage.For(new DateOnly(2027, 1, 1)).Hourly));
        Assert.Contains("ПМС № 235", MinimumWage.For(new DateOnly(2027, 6, 1)).Source);
        Assert.Throws<RegulatoryDataMissingException>(() => MinimumWage.For(new DateOnly(2028, 1, 1)));
        Assert.Throws<RegulatoryDataMissingException>(() => MinimumWage.For(new DateOnly(2024, 12, 31)));
    }

    [Fact]
    public void Hiring_checks_the_minimum_wage_of_the_start_date_and_of_today()
    {
        var today = new DateOnly(2026, 12, 18);
        Assert.Contains(PayrollService.MinimumWageErrors(Emp(620.19m, new DateOnly(2026, 3, 1)), new DateOnly(2026, 3, 1), today), m => m.Contains("620,20") || m.Contains("620.20"));
        Assert.Empty(PayrollService.MinimumWageErrors(Emp(620.20m, new DateOnly(2026, 3, 1)), new DateOnly(2026, 3, 1), today));
        // Hired in 2027: 660 applies.
        Assert.NotEmpty(PayrollService.MinimumWageErrors(Emp(659.99m, new DateOnly(2027, 2, 1)), new DateOnly(2027, 2, 1), today));
        Assert.Empty(PayrollService.MinimumWageErrors(Emp(660m, new DateOnly(2027, 2, 1)), new DateOnly(2027, 2, 1), today));
        // Hired in 2025 at 560 (above 550.66): fine for a contract that ended in 2025, refused for one still running today.
        var ended = Emp(560m, new DateOnly(2025, 3, 1));
        ended.EndDate = new DateOnly(2025, 12, 31);
        Assert.Empty(PayrollService.MinimumWageErrors(ended, ended.StartDate, today));
        Assert.NotEmpty(PayrollService.MinimumWageErrors(Emp(560m, new DateOnly(2025, 3, 1)), new DateOnly(2025, 3, 1), today));
        // A start date without a verified minimum wage is refused instead of using another year's figure.
        Assert.Contains(PayrollService.MinimumWageErrors(Emp(5000m, new DateOnly(2028, 1, 3)), new DateOnly(2028, 1, 3), today), m => m.Contains("Няма потвърдена"));
    }

    [Fact]
    public async Task Payroll_stops_when_a_salary_is_below_the_new_minimum_wage()
    {
        await using var t = await TestDb.CreateAsync();
        var svc = new PayrollService(t.Db, t.Ledger);
        // Hired in 2025 at 600 (legal then), written directly as an old record; the 2026 minimum is 620.20.
        var e = Emp(600m, new DateOnly(2025, 1, 1));
        e.CompanyId = t.Company.Id;
        t.Db.Employees.Add(e);
        await t.Db.SaveChangesAsync();
        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => svc.CalculateAsync(t.Company.Id, 2026, 3));
        Assert.Contains(ex.Errors, m => m.Contains("под минималната работна заплата") && (m.Contains("620,20") || m.Contains("620.20")));
        Assert.False(await t.Db.PayrollRuns.AnyAsync());
    }

    [Fact]
    public async Task Payroll_for_an_unsupported_year_is_refused_with_a_clear_message()
    {
        await using var t = await TestDb.CreateAsync();
        var svc = new PayrollService(t.Db, t.Ledger);
        var e = Emp(2000m);
        e.CompanyId = t.Company.Id;
        await svc.SaveEmployeeAsync(e);
        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => svc.CalculateAsync(t.Company.Id, 2027, 1));
        Assert.Contains(ex.Errors, m => m.Contains("Няма потвърдени осигурителни ставки") && m.Contains("2027"));
        Assert.False(await t.Db.PayrollRuns.AnyAsync());
    }

    [Fact]
    public async Task Employees_can_be_hired_for_2027_against_the_confirmed_minimum_wage()
    {
        await using var t = await TestDb.CreateAsync();
        var svc = new PayrollService(t.Db, t.Ledger);
        var ok = Emp(660m, new DateOnly(2027, 1, 4));
        ok.CompanyId = t.Company.Id;
        await svc.SaveEmployeeAsync(ok);
        var low = Emp(659.99m, new DateOnly(2027, 1, 4));
        low.Egn = "8802021006";
        low.CompanyId = t.Company.Id;
        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => svc.SaveEmployeeAsync(low));
        Assert.Equal(["минимална"], ex.Errors.Select(m => m.Contains("минималната работна заплата") ? "минимална" : m).Distinct().ToList());
    }

    [Fact]
    public async Task Preliminary_payroll_for_2027_computes_only_confirmed_amounts_and_saves_nothing()
    {
        await using var t = await TestDb.CreateAsync();
        var svc = new PayrollService(t.Db, t.Ledger);
        var e = Emp(2000m);
        e.CompanyId = t.Company.Id;
        await svc.SaveEmployeeAsync(e);
        var below = Emp(630m);
        below.Egn = "8802021006";
        below.LastName = "Иванова";
        below.CompanyId = t.Company.Id;
        await svc.SaveEmployeeAsync(below);
        // December 2026 is calculated with confirmed parameters; the preliminary run must not touch it.
        var december = await svc.CalculateAsync(t.Company.Id, 2026, 12);
        var decemberNet = december.Payslips.Select(p => p.Net).ToList();

        // The final payroll for January 2027 stays blocked.
        await Assert.ThrowsAsync<ValidationFailedException>(() => svc.CalculateAsync(t.Company.Id, 2027, 1));
        var pre = await svc.PreliminaryAsync(t.Company.Id, 2027, 1);

        Assert.False(pre.IsFinal);
        Assert.Contains(pre.NotComputed, m => m.Contains("2027") && m.Contains("осигуровки"));
        var row = pre.Rows.Single(r => r.EmployeeId == e.Id).Earnings;
        // Full month worked: base 2000.00; one full year of service at 0.6% = 12.00; gross 2012.00.
        Assert.Equal(2000m, row.BasePay);
        Assert.Equal(12m, row.ExperiencePay);
        Assert.Equal(2012m, row.Gross);
        // Nothing that depends on the 2027 social security budget is filled in, and nothing is copied from 2026.
        Assert.Equal(0m, row.InsurableIncome);
        Assert.Equal(0m, row.EmployeeContributions);
        Assert.Equal(0m, row.IncomeTax);
        Assert.Equal(0m, row.Net);
        // The confirmed 2027 minimum wage (660 €) is checked.
        Assert.Contains(pre.Warnings, w => w.Contains("Иванова") && w.Contains("660"));

        await using var check = t.NewContext();
        var runs = await check.PayrollRuns.Include(r => r.Payslips).ToListAsync();
        Assert.Equal((2026, 12), (runs.Single().Year, runs.Single().Month));
        Assert.Equal(decemberNet, runs.Single().Payslips.OrderBy(p => p.Id).Select(p => p.Net).ToList());
    }

    [Fact]
    public async Task A_missing_minimum_insurable_income_table_stops_the_payroll()
    {
        await using var t = await TestDb.CreateAsync();
        var svc = new PayrollService(t.Db, t.Ledger);
        var e = Emp(2000m, nkpd: "");
        e.CompanyId = t.Company.Id;
        await svc.SaveEmployeeAsync(e);
        // Without an НКПД code there is no qualification group, so no МОД: the payroll stops, nothing is assumed.
        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => svc.CalculateAsync(t.Company.Id, 2026, 8));
        Assert.Contains(ex.Errors, m => m.Contains("НКПД"));
        // 2027: no promulgated ЗБДОО 2027 and no imported table, so the payroll is refused.
        e.NkpdCode = Nomenclatures.PayrollFixtures.Accountant;
        await svc.SaveEmployeeAsync(e);
        ex = await Assert.ThrowsAsync<ValidationFailedException>(() => svc.CalculateAsync(t.Company.Id, 2027, 1));
        Assert.Contains(ex.Errors, m => m.Contains("2027"));
        var run = await svc.CalculateAsync(t.Company.Id, 2026, 3);
        Assert.Single(run.Payslips);
    }

    [Fact]
    public void Part_time_employee_is_insured_on_the_prorated_minimum_insurable_income()
    {
        // August 2026, КИД 69.20, НКПД group 2: appendix 1A = 826. Four hours a day: МОД 413, gross 700 x 4/8 = 350.
        var e = Emp(700m, hours: 4);
        var p = PayrollCalculator.Calculate(e, Company("6920"), 2026, 8, []);
        Assert.Equal(350m, p.Gross);
        // Base 413 -> 27.18 + 9.09 + 5.78 + 1.65 + 13.22 = 56.92; tax (350 - 56.92) x 10% = 29.31; net 263.77.
        AssertEmployeeSide(p, 413m, 56.92m, 29.31m, 263.77m);
    }

    [Fact]
    public void Full_time_salary_below_the_activity_minimum_is_insured_on_the_minimum()
    {
        // August 2026, group 2, 826 > gross 700. Base 826 -> 54.35 + 18.17 + 11.56 + 3.30 + 26.43 = 113.81; tax 58.62; net 527.57.
        var p = PayrollCalculator.Calculate(Emp(700m), Company("6920"), 2026, 8, []);
        AssertEmployeeSide(p, 826m, 113.81m, 58.62m, 527.57m);
    }

    [Fact]
    public void Contract_terminated_mid_month_is_paid_only_for_days_under_contract()
    {
        // March 2026 has 21 working days (3 March is a holiday). Contract ends Friday 13 March: 9 working days.
        var e = Emp(2100m);
        e.EndDate = new DateOnly(2026, 3, 13);
        var p = PayrollCalculator.Calculate(e, Company(), 2026, 3, []);
        Assert.Equal((9, 12), (p.DaysWorked, p.DaysOutsideContract));
        Assert.Equal(900m, p.Gross); // 2100 / 21 x 9
        // МОД (Appendix 1, row 70, group 2) prorated for 9 of 21 days stays below 900. Base 900 -> 59.22 + 19.80 + 12.60 + 3.60 + 28.80 = 124.02; tax 77.60; net 698.38.
        AssertEmployeeSide(p, 900m, 124.02m, 77.60m, 698.38m);
    }

    [Fact]
    public void Manual_minimum_insurable_income_does_not_replace_a_missing_table()
    {
        // Changed with the 2026 normative audit: 2027 has no published МОД table; a complete manual entry used to be
        // accepted if it was not below the 2027 minimum wage. КСО, чл. 6, ал. 2, т. 3 leaves the МОД to the budget act
        // alone, so no typed value replaces the missing table, whatever its amount.
        foreach (var amount in new[] { 600m, 660m, 1000m })
        {
            var e = Emp(2000m, start: new DateOnly(2027, 1, 1));
            e.MinimumInsurableIncomeOverride = amount;
            e.MinimumInsurableIncomeLaw = "ЗБДОО 2027";
            e.MinimumInsurableIncomeAppendix = "Приложение № 1";
            e.MinimumInsurableIncomeRow = 70;
            e.MinimumInsurableIncomeActivityCode = "69.20";
            e.MinimumInsurableIncomeGroup = 2;
            var (basis, errors) = PayrollNormative.TryResolve(Company(), e, new DateOnly(2027, 1, 31));
            Assert.Null(basis);
            Assert.Contains(errors, m => m.Contains("няма обнародвана и импортирана таблица") && m.Contains("не замества липсващ справочник"));
        }
    }
}
