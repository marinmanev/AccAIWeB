using AccAI.Core.Entities;
using AccAI.Core.Payroll;
using AccAI.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Tests;

public class PayrollTests
{
    [Fact]
    public void OrthodoxEasterAndHolidays()
    {
        Assert.Equal(new DateOnly(2026, 4, 12), WorkCalendar.OrthodoxEaster(2026));
        Assert.Equal(new DateOnly(2025, 4, 20), WorkCalendar.OrthodoxEaster(2025));
        Assert.Equal(new DateOnly(2027, 5, 2), WorkCalendar.OrthodoxEaster(2027));
        Assert.Contains(new DateOnly(2025, 12, 31), WorkCalendar.Holidays(2025)); // one-off euro changeover day
        Assert.Contains(new DateOnly(2026, 1, 2), WorkCalendar.Holidays(2026));  // one-off euro changeover day
        Assert.False(WorkCalendar.IsWorkingDay(new DateOnly(2025, 12, 31)));
        Assert.False(WorkCalendar.IsWorkingDay(new DateOnly(2026, 1, 2)));
        Assert.True(WorkCalendar.IsWorkingDay(new DateOnly(2026, 1, 5)));
        var h = WorkCalendar.Holidays(2026);
        Assert.Contains(new DateOnly(2026, 4, 10), h);  // Good Friday
        Assert.Contains(new DateOnly(2026, 4, 13), h);  // Easter Monday
        Assert.Contains(new DateOnly(2026, 5, 25), h);  // 24 May is a Sunday
        Assert.Contains(new DateOnly(2026, 9, 7), h);   // 6 September is a Sunday
        Assert.Contains(new DateOnly(2026, 12, 28), h); // 26 December is a Saturday
        Assert.Equal(21, WorkCalendar.WorkingDays(2026, 3).Count);
        Assert.Equal(20, WorkCalendar.WorkingDays(2026, 4).Count);
    }

    [Fact]
    public void FullMonthWithExperience()
    {
        var p = PayrollCalculator.Calculate(Emp(), Company(), 2026, 3, Array.Empty<Absence>());
        Assert.Equal(21, p.DaysWorked);
        Assert.Equal((2000m, 72m, 2072m), (p.BasePay, p.ExperiencePay, p.Gross)); // 6 years x 0.6% = 3.6%
        Assert.Equal((136.34m, 45.58m, 29.01m, 8.29m, 66.30m), (p.EePension, p.EeUpf, p.EeSickness, p.EeUnemployment, p.EeHealth));
        Assert.Equal((170.32m, 58.02m, 43.51m, 12.43m, 8.29m, 0m, 99.46m),
            (p.ErPension, p.ErUpf, p.ErSickness, p.ErUnemployment, p.ErAccident, p.ErGuarantee, p.ErHealth));
        Assert.Equal(1786.48m, p.TaxableIncome);
        Assert.Equal(178.65m, p.IncomeTax);
        Assert.Equal(1607.83m, p.Net);
    }

    [Fact]
    public void SickLeavePaysFirstTwoWorkingDaysByEmployerAndIncludesPayInInsurableIncome()
    {
        var sick = new Absence { Type = AbsenceType.SickLeave, From = new DateOnly(2026, 3, 9), To = new DateOnly(2026, 3, 13) };
        var leave = new Absence { Type = AbsenceType.PaidLeave, From = new DateOnly(2026, 3, 16), To = new DateOnly(2026, 3, 17) };
        var p = PayrollCalculator.Calculate(Emp(), Company(), 2026, 3, new[] { sick, leave });
        Assert.Equal((14, 2, 3, 2), (p.DaysWorked, p.SickDaysEmployer, p.SickDaysNoi, p.PaidLeaveDays));
        var daily = 2000m / 21 * 1.036m;
        Assert.Equal(decimal.Round(daily * 2 * 0.7m, 2), p.SickPay);
        Assert.Equal(decimal.Round(daily * 2, 2), p.LeavePay);
        Assert.Equal(p.Gross, p.InsurableIncome);
    }

    [Fact]
    public void AdjacentSickLeaveCertificatesAreOneContinuousEpisode()
    {
        var records = new[]
        {
            new Absence { Type = AbsenceType.SickLeave, From = new DateOnly(2026, 3, 9), To = new DateOnly(2026, 3, 10) },
            new Absence { Type = AbsenceType.SickLeave, From = new DateOnly(2026, 3, 11), To = new DateOnly(2026, 3, 13) },
        };
        var p = PayrollCalculator.Calculate(Emp(), Company(), 2026, 3, records);
        Assert.Equal(2, p.SickDaysEmployer);
        Assert.Equal(3, p.SickDaysNoi);
    }

    [Fact]
    public void AGapBetweenSickEpisodesRestartsEmployerPaidDays()
    {
        var records = new[]
        {
            new Absence { Type = AbsenceType.SickLeave, From = new DateOnly(2026, 3, 9), To = new DateOnly(2026, 3, 10) },
            new Absence { Type = AbsenceType.SickLeave, From = new DateOnly(2026, 3, 12), To = new DateOnly(2026, 3, 13) },
        };
        var p = PayrollCalculator.Calculate(Emp(), Company(), 2026, 3, records);
        Assert.Equal(4, p.SickDaysEmployer);
        Assert.Equal(0, p.SickDaysNoi);
    }

    [Fact]
    public async Task SickLeaveContinuationAcrossMonthDoesNotRestartEmployerPaidDays()
    {
        await using var t = await TestDb.CreateAsync();
        var svc = new PayrollService(t.Db, t.Ledger);
        var employee = Emp();
        employee.CompanyId = t.Company.Id;
        await svc.SaveEmployeeAsync(employee);
        t.Db.Absences.AddRange(
            new Absence
            {
                EmployeeId = employee.Id, Type = AbsenceType.SickLeave, From = new DateOnly(2026, 2, 26), To = new DateOnly(2026, 2, 27),
                SicknessInsuranceServiceMonthsAtStart = 6,
            },
            new Absence { EmployeeId = employee.Id, Type = AbsenceType.SickLeave, From = new DateOnly(2026, 2, 28), To = new DateOnly(2026, 3, 3) });
        await t.Db.SaveChangesAsync();

        var run = await svc.CalculateAsync(t.Company.Id, 2026, 3);
        var slip = Assert.Single(run.Payslips);
        Assert.Equal(0, slip.SickDaysEmployer);
        Assert.Equal(1, slip.SickDaysNoi); // 3 March is a public holiday, not a working sick-leave day.
    }

    [Fact]
    public async Task GeneralIllnessRequiresSixVerifiedMonthsOfSicknessAndMaternityInsurance()
    {
        await using var t = await TestDb.CreateAsync();
        var svc = new PayrollService(t.Db, t.Ledger);
        var employee = Emp();
        employee.CompanyId = t.Company.Id;
        await svc.SaveEmployeeAsync(employee);
        t.Db.Absences.Add(new Absence
        {
            EmployeeId = employee.Id, Type = AbsenceType.SickLeave,
            From = new DateOnly(2026, 3, 9), To = new DateOnly(2026, 3, 13),
            SickLeaveReason = SickLeaveReason.GeneralIllness,
            SicknessInsuranceServiceMonthsAtStart = 5.5m,
        });
        await t.Db.SaveChangesAsync();

        var error = await Assert.ThrowsAsync<ValidationFailedException>(() => svc.CalculateAsync(t.Company.Id, 2026, 3));
        Assert.Contains(error.Errors, x => x.Contains("под 6 месеца"));
    }

    [Fact]
    public async Task SickLeaveContinuationInheritsInsuranceServiceFromFirstRecord()
    {
        await using var t = await TestDb.CreateAsync();
        var svc = new PayrollService(t.Db, t.Ledger);
        var employee = Emp();
        employee.CompanyId = t.Company.Id;
        await svc.SaveEmployeeAsync(employee);

        var first = await svc.SaveAbsenceAsync(new Absence
        {
            EmployeeId = employee.Id, Type = AbsenceType.SickLeave,
            From = new DateOnly(2026, 3, 9), To = new DateOnly(2026, 3, 10),
            SickLeaveReason = SickLeaveReason.GeneralIllness,
            SicknessInsuranceServiceMonthsAtStart = 6.25m,
        });
        var continuation = await svc.SaveAbsenceAsync(new Absence
        {
            EmployeeId = employee.Id, Type = AbsenceType.SickLeave,
            From = new DateOnly(2026, 3, 11), To = new DateOnly(2026, 3, 13),
        });

        Assert.Equal(first.SickLeaveReason, continuation.SickLeaveReason);
        Assert.Equal(6.25m, continuation.SicknessInsuranceServiceMonthsAtStart);
    }

    [Fact]
    public async Task GeneralIllnessRequiresServiceMonthsToBeVerified()
    {
        await using var t = await TestDb.CreateAsync();
        var svc = new PayrollService(t.Db, t.Ledger);
        var employee = Emp();
        employee.CompanyId = t.Company.Id;
        await svc.SaveEmployeeAsync(employee);
        t.Db.Absences.Add(new Absence
        {
            EmployeeId = employee.Id, Type = AbsenceType.SickLeave,
            From = new DateOnly(2026, 3, 9), To = new DateOnly(2026, 3, 13),
        });
        await t.Db.SaveChangesAsync();

        var error = await Assert.ThrowsAsync<ValidationFailedException>(() => svc.CalculateAsync(t.Company.Id, 2026, 3));
        Assert.Contains(error.Errors, x => x.Contains("липсва потвърден осигурителен стаж"));
    }

    [Fact]
    public async Task WorkAccidentDoesNotRequireSixMonthsOfSicknessInsuranceService()
    {
        await using var t = await TestDb.CreateAsync();
        var svc = new PayrollService(t.Db, t.Ledger);
        var employee = Emp();
        employee.CompanyId = t.Company.Id;
        await svc.SaveEmployeeAsync(employee);
        t.Db.Absences.Add(new Absence
        {
            EmployeeId = employee.Id, Type = AbsenceType.SickLeave,
            From = new DateOnly(2026, 3, 9), To = new DateOnly(2026, 3, 13),
            SickLeaveReason = SickLeaveReason.WorkAccident,
        });
        await t.Db.SaveChangesAsync();

        var run = await svc.CalculateAsync(t.Company.Id, 2026, 3);
        var slip = Assert.Single(run.Payslips);
        Assert.Equal(2, slip.SickDaysEmployer);
        Assert.Equal(3, slip.SickDaysNoi);
    }

    [Fact]
    public async Task PersonUnderEighteenDoesNotNeedSixMonthsForGeneralIllness()
    {
        await using var t = await TestDb.CreateAsync();
        var svc = new PayrollService(t.Db, t.Ledger);
        var employee = Emp(egn: "0841010001"); // 01.01.2008 (month 41 encodes January 2000s).
        employee.CompanyId = t.Company.Id;
        await svc.SaveEmployeeAsync(employee);
        t.Db.Absences.Add(new Absence
        {
            EmployeeId = employee.Id, Type = AbsenceType.SickLeave,
            From = new DateOnly(2025, 3, 10), To = new DateOnly(2025, 3, 13),
            SickLeaveReason = SickLeaveReason.GeneralIllness,
        });
        await t.Db.SaveChangesAsync();

        var run = await svc.CalculateAsync(t.Company.Id, 2025, 3);
        var slip = Assert.Single(run.Payslips);
        Assert.Equal(2, slip.SickDaysEmployer);
        Assert.Equal(2, slip.SickDaysNoi);
    }

    [Fact]
    public async Task PaidLeaveUsesLastPostedPriorMonthWithTenWorkedDaysAndCoefficient()
    {
        await using var t = await TestDb.CreateAsync();
        var svc = new PayrollService(t.Db, t.Ledger);
        var employee = Emp();
        employee.CompanyId = t.Company.Id;
        await svc.SaveEmployeeAsync(employee);
        var march = await svc.CalculateAsync(t.Company.Id, 2026, 3);
        await svc.PostAsync(march.Id);

        employee.BaseSalary = 2400m;
        await svc.SaveEmployeeAsync(employee);
        t.Db.Absences.Add(new Absence
        {
            EmployeeId = employee.Id, Type = AbsenceType.PaidLeave,
            From = new DateOnly(2026, 4, 1), To = new DateOnly(2026, 4, 1),
        });
        await t.Db.SaveChangesAsync();

        var april = await svc.CalculateAsync(t.Company.Id, 2026, 4);
        var slip = Assert.Single(april.Payslips);
        Assert.Equal(103.60m, slip.LeavePay); // March gross daily basis × 21/20 workday coefficient.
    }

    [Fact]
    public void PaidLeaveUsesHistoricalDailyBaseWhenSupplied()
    {
        var leaveDays = new[] { new DateOnly(2026, 3, 16), new DateOnly(2026, 3, 17) };
        var absences = new[] { new Absence { Type = AbsenceType.PaidLeave, From = leaveDays[0], To = leaveDays[1] } };
        var bases = leaveDays.ToDictionary(d => d, _ => 123.45m);
        var p = PayrollCalculator.Calculate(Emp(), Company(), 2026, 3, absences, paidLeaveDailyBases: bases);
        Assert.Equal(246.90m, p.LeavePay);
    }

    [Fact]
    public void PartTimeSalaryIsProratedByContractHours()
    {
        var employee = Emp();
        employee.HoursPerDay = 4;
        var p = PayrollCalculator.Calculate(employee, Company(), 2026, 3, Array.Empty<Absence>());
        Assert.Equal(1000m, p.BasePay);
        Assert.Equal(36m, p.ExperiencePay);
        Assert.Equal(1036m, p.Gross);
    }

    [Fact]
    public void MinimumInsurableIncomeFromAppendix1AIsAppliedInAugust2026()
    {
        var employee = Emp(salary: 400m);
        employee.NkpdCode = "14111001"; // qualifying group 1
        var company = Company();
        company.ActivityCode = "5510"; // accommodation activity; group 1 floor in Appendix 1A
        var p = PayrollCalculator.Calculate(employee, company, 2026, 8, Array.Empty<Absence>());
        Assert.Equal(1100m, p.InsurableIncome);
    }

    [Fact]
    public void InsurableIncomeIsCappedAndCapRisesInAugust()
    {
        var e = Emp(salary: 5000m, egn: "5503150017"); // born 1955: no УПФ
        var march = PayrollCalculator.Calculate(e, Company(), 2026, 3, Array.Empty<Absence>());
        Assert.Equal(2111.64m, march.InsurableIncome);
        Assert.Equal((0m, 0m), (march.EeUpf, march.ErUpf));
        Assert.Equal(decimal.Round(2111.64m * 0.0878m, 2), march.EePension);
        var august = PayrollCalculator.Calculate(e, Company(), 2026, 8, Array.Empty<Absence>());
        Assert.Equal(2300m, august.InsurableIncome);
    }

    [Fact]
    public void JoiningMidMonthIsPaidForDaysUnderContract()
    {
        var e = Emp();
        e.StartDate = new DateOnly(2026, 3, 16);
        e.PriorExperienceYears = 0;
        var p = PayrollCalculator.Calculate(e, Company(), 2026, 3, Array.Empty<Absence>());
        Assert.Equal((12, 9), (p.DaysWorked, p.DaysOutsideContract));
        Assert.Equal(decimal.Round(2000m / 21 * 12, 2), p.BasePay);
    }

    [Fact]
    public void Paid_and_unpaid_leave_are_counted_separately_and_payroll_totals_reconcile()
    {
        var employee = Emp();
        var workingDays = WorkCalendar.WorkingDays(2026, 3);
        var paidLeaveDay = workingDays[0];
        var unpaidLeaveDay = workingDays[1];
        var absences = new[]
        {
            new Absence { EmployeeId = employee.Id, Type = AbsenceType.PaidLeave, From = paidLeaveDay, To = paidLeaveDay },
            new Absence { EmployeeId = employee.Id, Type = AbsenceType.UnpaidLeave, From = unpaidLeaveDay, To = unpaidLeaveDay },
        };

        var payslip = PayrollCalculator.Calculate(employee, Company(), 2026, 3, absences);

        Assert.Equal(workingDays.Count, payslip.WorkingDays);
        Assert.Equal(workingDays.Count - 2, payslip.DaysWorked);
        Assert.Equal(1, payslip.PaidLeaveDays);
        Assert.Equal(1, payslip.UnpaidDays);
        Assert.Equal(0, payslip.DaysOutsideContract);
        Assert.Equal(payslip.BasePay + payslip.ExperiencePay + payslip.LeavePay + payslip.SickPay + payslip.Bonus, payslip.Gross);
        Assert.Equal(payslip.Gross - payslip.EmployeeContributions, payslip.TaxableIncome);
        Assert.Equal(payslip.Gross - payslip.EmployeeContributions - payslip.IncomeTax, payslip.Net);
    }

    [Fact]
    public async Task PostingPayrollAndDeclarations()
    {
        await using var t = await TestDb.CreateAsync();
        var svc = new PayrollService(t.Db, t.Ledger);
        var e = Emp();
        e.CompanyId = t.Company.Id;
        await svc.SaveEmployeeAsync(e);
        var run = await svc.CalculateAsync(t.Company.Id, 2026, 3, new Dictionary<int, decimal> { [e.Id] = 100m });
        var slip = Assert.Single(run.Payslips);
        Assert.Equal(2172m, slip.Gross);

        await svc.PostAsync(run.Id);
        var lines = await t.Db.JournalLines.Include(l => l.Account).Where(l => l.JournalEntryId == run.JournalEntryId).ToListAsync();
        decimal Dr(string code) => lines.Where(l => l.Account!.Code == code).Sum(l => l.Debit);
        decimal Cr(string code) => lines.Where(l => l.Account!.Code == code).Sum(l => l.Credit);
        Assert.Equal(2172m, Dr("604"));
        Assert.Equal(slip.Net, Cr("421") - Dr("421"));
        Assert.Equal(slip.IncomeTax, Cr("454"));
        Assert.Equal(slip.EmployerContributions, Dr("605"));
        Assert.Equal(slip.EeHealth + slip.ErHealth, Cr("4612"));
        Assert.Equal(slip.EeUpf + slip.ErUpf, Cr("4613"));

        await Assert.ThrowsAsync<ValidationFailedException>(() => svc.CalculateAsync(t.Company.Id, 2026, 3));
        var d6 = await svc.D6Async(t.Company.Id, 2026, 3);
        Assert.Equal(slip.EmployeeContributions + slip.EmployerContributions + slip.IncomeTax, d6.Sum(r => r.Amount));

        await svc.UnpostAsync(run.Id);
        var again = await svc.CalculateAsync(t.Company.Id, 2026, 3);
        Assert.Equal(2172m, again.Payslips.Single().Gross); // the bonus is kept
    }

    [Fact]
    public async Task NapFilesD1AndD6()
    {
        await using var t = await TestDb.CreateAsync();
        var svc = new PayrollService(t.Db, t.Ledger);
        var e = Emp();
        e.CompanyId = t.Company.Id;
        await svc.SaveEmployeeAsync(e);
        await svc.CalculateAsync(t.Company.Id, 2026, 3);

        var missing = await Assert.ThrowsAsync<ValidationFailedException>(() => svc.D1FileAsync(t.Company.Id, 2026, 3));
        Assert.Contains(missing.Errors, m => m.Contains("НКПД"));

        t.Company.ActivityCode = "6920";
        t.Company.MainActivityNumber = "1";
        e.NkpdCode = "24112001";
        await t.Db.SaveChangesAsync();

        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        var enc = System.Text.Encoding.GetEncoding(1251);
        var d1 = await svc.D1FileAsync(t.Company.Id, 2026, 3);
        Assert.Equal(26, d1[^1]);
        var line = enc.GetString(d1, 0, d1.Length - 1).TrimEnd('\r', '\n');
        Assert.DoesNotContain("\n", line);
        var f = line.Split(',');
        Assert.Equal(53, f.Length);
        Assert.Equal("3", f[0]);
        Assert.Equal("2026", f[1]);
        Assert.Equal("\"7501020018\"", f[3]);
        Assert.Equal("\"ИВАНОВ\"", f[5]);
        Assert.Equal("\"ИП\"", f[6]);
        Assert.Equal("2", f[27]);
        Assert.Equal("\"6920\"", f[28]);

        var d6 = await svc.D6FileAsync(t.Company.Id, 2026, 3);
        Assert.Equal(26, d6[^1]);
        var d6f = enc.GetString(d6, 0, d6.Length - 1).TrimEnd('\r', '\n').Split(',');
        Assert.Equal(59, d6f.Length);
        Assert.Contains("31/03/2026", d6f);
    }

    [Fact]
    public async Task UnpaidLeaveIsSplitAfterThirtyWorkingDaysForD1()
    {
        await using var t = await TestDb.CreateAsync();
        var svc = new PayrollService(t.Db, t.Ledger);
        var e = Emp();
        e.CompanyId = t.Company.Id;
        await svc.SaveEmployeeAsync(e);
        t.Db.Absences.Add(new Absence
        {
            EmployeeId = e.Id, Type = AbsenceType.UnpaidLeave,
            From = new DateOnly(2026, 1, 1), To = new DateOnly(2026, 2, 28),
        });
        await t.Db.SaveChangesAsync();

        var split = await svc.UnpaidLeaveDaysForMonthAsync(e.Id, 2026, 2);
        var january = WorkCalendar.WorkingDays(2026, 1).Count;
        var february = WorkCalendar.WorkingDays(2026, 2).Count;
        Assert.Equal(Math.Min(february, Math.Max(0, 30 - january)), split.Counted);
        Assert.Equal(february - split.Counted, split.NotCounted);
    }

    [Fact]
    public async Task D1AndD6AreBlockedWhenUnpaidLeaveHealthBasisIsUnknown()
    {
        await using var t = await TestDb.CreateAsync();
        var svc = new PayrollService(t.Db, t.Ledger);
        var e = Emp();
        e.CompanyId = t.Company.Id;
        e.NkpdCode = "24112001";
        await svc.SaveEmployeeAsync(e);
        var run = await svc.CalculateAsync(t.Company.Id, 2026, 3);
        t.Db.Absences.Add(new Absence
        {
            EmployeeId = e.Id, Type = AbsenceType.UnpaidLeave,
            From = new DateOnly(2026, 3, 16), To = new DateOnly(2026, 3, 16),
        });
        await t.Db.SaveChangesAsync();

        var d1 = await Assert.ThrowsAsync<ValidationFailedException>(() => svc.D1Async(t.Company.Id, 2026, 3));
        Assert.Contains(d1.Errors, x => x.Contains("осигурен на друго основание"));
        await Assert.ThrowsAsync<ValidationFailedException>(() => svc.D6Async(t.Company.Id, 2026, 3));
        await Assert.ThrowsAsync<ValidationFailedException>(() => svc.D1FileAsync(t.Company.Id, 2026, 3));
        await Assert.ThrowsAsync<ValidationFailedException>(() => svc.PostAsync(run.Id));
    }

    [Fact]
    public async Task EmployeeValidation()
    {
        await using var t = await TestDb.CreateAsync();
        var svc = new PayrollService(t.Db, t.Ledger);
        var e = Emp(salary: 500m, egn: "1234567890");
        e.CompanyId = t.Company.Id;
        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => svc.SaveEmployeeAsync(e));
        Assert.Contains(ex.Errors, m => m.Contains("ЕГН"));
        Assert.Contains(ex.Errors, m => m.Contains("минималната"));
    }

    private static Company Company() => new() { Id = 1, AccidentRate = 0.4m };

    private static Employee Emp(decimal salary = 2000m, string egn = "7501020018") => new()
    {
        Id = 0, FirstName = "Иван", MiddleName = "Петров", LastName = "Иванов", Egn = egn, Position = "Счетоводител",
        StartDate = new DateOnly(2025, 1, 1), BaseSalary = salary, PriorExperienceYears = 5,
        // Before 01.08.2026 AccAI has no verified МОД table, so the accountant enters it with its source.
        MinimumInsurableIncomeOverride = TestDb.ManualMinimumInsurableIncome, MinimumInsurableIncomeSource = TestDb.ManualMinimumInsurableIncomeSource,
    };
}
