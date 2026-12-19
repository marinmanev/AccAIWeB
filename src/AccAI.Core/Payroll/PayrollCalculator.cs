using AccAI.Core.Documents;
using AccAI.Core.Entities;
using AccAI.Core.Validation;

namespace AccAI.Core.Payroll;

/// <summary>Computes one employee's payslip for a month.</summary>
public static class PayrollCalculator
{
    private static decimal R(decimal v) => DocumentCalculator.Round(v);

    /// <param name="absences">The employee's absences touching the month (and sick leaves that started earlier).</param>
    public static Payslip Calculate(
        Employee e, Company company, int year, int month, IEnumerable<Absence> absences, decimal bonus = 0,
        IReadOnlyDictionary<DateOnly, decimal>? paidLeaveDailyBases = null,
        IReadOnlyDictionary<DateOnly, decimal>? sickLeaveDailyBases = null,
        PayrollRates? rates = null, PayrollNormativeBasis? normative = null)
    {
        var monthEnd = new DateOnly(year, month, DateTime.DaysInMonth(year, month));
        // The caller passes the rates resolved from the versioned rule store; without them the verified static table applies.
        rates ??= PayrollRates.For(monthEnd);
        var p = Earnings(e, year, month, absences, bonus, paidLeaveDailyBases, sickLeaveDailyBases, rates.EmployerSickPayPercent);

        // КИД, НКПД, МОД and ТЗПБ from the official nomenclatures and tables; an unknown code or a missing row stops here.
        normative ??= PayrollNormative.Resolve(company, e, monthEnd);
        p.ActivityCode = normative.Activity.Code;
        p.NkpdCode = normative.Occupation.Code;
        p.QualificationGroup = normative.QualificationGroup;
        p.MinimumInsurableIncome = normative.MinimumInsurableIncome;
        p.MinimumInsurableIncomeRow = normative.MinimumInsurableIncomeRow;
        p.MinimumInsurableIncomeManual = normative.MinimumInsurableIncomeManual;
        p.MinimumInsurableIncomeSource = normative.MinimumInsurableIncomeSource;
        p.AccidentRate = normative.AccidentRate;
        p.AccidentRateManual = normative.AccidentRateManual;
        p.AccidentRateSource = normative.AccidentRateSource;

        // Note 1 to Appendix 1/1A: for part-time work or an incomplete month the МОД is proportional to the statutory
        // working time and to the full number of working days of the month. The table amount is the full-time monthly
        // value; it is prorated exactly once here (hours, then insured days). Employer-paid sick days count as insured
        // (КСО, чл. 40, ал. 5). Days outside the contract, unpaid leave and days paid by НОИ are not insured days.
        var minimumForMonth = MinimumInsurableIncomeForMonth(normative.MinimumInsurableIncome, e.HoursPerDay,
            p.DaysWorked + p.PaidLeaveDays + p.SickDaysEmployer, p.WorkingDays);
        p.InsurableIncome = Math.Min(Math.Max(p.Gross, minimumForMonth), rates.MaxInsurableIncome);
        var old = BulgarianIds.BirthDateFromEgn(e.Egn) is { Year: < 1960 };
        var b = p.InsurableIncome;
        p.EePension = R(b * (old ? rates.EePensionOld : rates.EePension) / 100m);
        p.ErPension = R(b * (old ? rates.ErPensionOld : rates.ErPension) / 100m);
        p.EeUpf = old ? 0 : R(b * rates.EeUpf / 100m);
        p.ErUpf = old ? 0 : R(b * rates.ErUpf / 100m);
        p.EeSickness = R(b * rates.EeSickness / 100m);
        p.ErSickness = R(b * rates.ErSickness / 100m);
        p.EeUnemployment = R(b * rates.EeUnemployment / 100m);
        p.ErUnemployment = R(b * rates.ErUnemployment / 100m);
        p.ErAccident = R(b * normative.AccidentRate / 100m);
        p.ErGuarantee = R(b * rates.ErGuarantee / 100m);
        p.EeHealth = R(b * rates.EeHealth / 100m);
        p.ErHealth = R(b * rates.ErHealth / 100m);

        p.TaxableIncome = p.Gross - p.EmployeeContributions;
        p.IncomeTax = R(Math.Max(p.TaxableIncome, 0) * rates.IncomeTax / 100m);
        p.Net = p.Gross - p.EmployeeContributions - p.IncomeTax;
        return p;
    }

    /// <summary>
    /// The МОД for the month: the full-time monthly amount × hours per day / 8 × insured working days / working days of
    /// the month. Applied to the unprorated table value only.
    /// </summary>
    public static decimal MinimumInsurableIncomeForMonth(decimal fullTimeMonthly, int hoursPerDay, int insuredDays, int workingDays) =>
        workingDays == 0 ? 0m : fullTimeMonthly * hoursPerDay / 8m * insuredDays / workingDays;

    /// <summary>
    /// Working days, absences and earnings of the month (gross pay), without contributions or tax.
    /// With <paramref name="employerSickPayPercent"/> null the employer-paid sick days are counted but not paid,
    /// because the percentage comes from the normative table of the period.
    /// </summary>
    public static Payslip Earnings(
        Employee e, int year, int month, IEnumerable<Absence> absences, decimal bonus,
        IReadOnlyDictionary<DateOnly, decimal>? paidLeaveDailyBases,
        IReadOnlyDictionary<DateOnly, decimal>? sickLeaveDailyBases,
        decimal? employerSickPayPercent)
    {
        var workingDays = WorkCalendar.WorkingDays(year, month);
        var monthEnd = new DateOnly(year, month, DateTime.DaysInMonth(year, month));
        var list = absences.ToList();
        // Since 01.01.2024 the employer pays the first two working days of one continuous
        // temporary-incapacity episode. A continuation certificate does not restart this count.
        var employerSickDays = SickEpisodes(list)
            .SelectMany(a => WorkingDaysBetween(a.From, a.To).Take(2)).ToHashSet();

        var experiencePercent = Math.Floor(ExperienceYears(e, monthEnd)) * e.ExperiencePercentPerYear;
        // BaseSalary is the full-time monthly amount; prorate it for part-time contracts.
        var daily = workingDays.Count == 0 ? 0 : e.BaseSalary * e.HoursPerDay / 8m / workingDays.Count;
        var dailyWithExperience = daily * (1 + experiencePercent / 100m);

        var p = new Payslip { EmployeeId = e.Id, WorkingDays = workingDays.Count, Bonus = bonus };
        decimal leavePay = 0, sickPay = 0;
        foreach (var day in workingDays)
        {
            if (!e.IsActiveOn(day)) { p.DaysOutsideContract++; continue; }
            var absence = list.Where(a => a.From <= day && a.To >= day).OrderBy(a => Priority(a.Type)).FirstOrDefault();
            switch (absence?.Type)
            {
                case null: p.DaysWorked++; break;
                case AbsenceType.PaidLeave:
                    p.PaidLeaveDays++;
                    leavePay += paidLeaveDailyBases?.GetValueOrDefault(day) ?? dailyWithExperience;
                    break;
                case AbsenceType.UnpaidLeave: p.UnpaidDays++; break;
                case AbsenceType.Maternity: p.MaternityDays++; break;
                case AbsenceType.SickLeave:
                    if (employerSickDays.Contains(day))
                    {
                        p.SickDaysEmployer++;
                        var basis = sickLeaveDailyBases?.GetValueOrDefault(day) ?? dailyWithExperience;
                        sickPay += basis * (employerSickPayPercent ?? 0m) / 100m;
                    }
                    else p.SickDaysNoi++;
                    break;
            }
        }

        p.BasePay = R(daily * p.DaysWorked);
        p.ExperiencePay = R(p.BasePay * experiencePercent / 100m);
        p.LeavePay = R(leavePay);
        p.SickPay = R(sickPay);
        p.Gross = p.BasePay + p.ExperiencePay + p.LeavePay + p.SickPay + p.Bonus;

        return p;
    }

    /// <summary>Continuous sick-leave episodes; adjacent or overlapping certificates are one episode.</summary>
    public static IReadOnlyList<(DateOnly From, DateOnly To)> SickEpisodes(IEnumerable<Absence> absences)
    {
        var episodes = new List<(DateOnly From, DateOnly To)>();
        foreach (var absence in absences.Where(a => a.Type == AbsenceType.SickLeave).OrderBy(a => a.From))
        {
            if (episodes.Count == 0 || absence.From > episodes[^1].To.AddDays(1))
            {
                episodes.Add((absence.From, absence.To));
                continue;
            }

            var last = episodes[^1];
            if (absence.To > last.To) episodes[^1] = (last.From, absence.To);
        }
        return episodes;
    }

    /// <summary>Years of experience at a date: prior experience plus full time with this employer.</summary>
    public static decimal ExperienceYears(Employee e, DateOnly at)
    {
        if (at < e.StartDate) return e.PriorExperienceYears;
        int years = at.Year - e.StartDate.Year;
        if (at < e.StartDate.AddYears(years)) years--;
        return e.PriorExperienceYears + years;
    }

    private static IEnumerable<DateOnly> WorkingDaysBetween(DateOnly from, DateOnly to)
    {
        for (var d = from; d <= to; d = d.AddDays(1))
            if (WorkCalendar.IsWorkingDay(d)) yield return d;
    }

    private static int Priority(AbsenceType t) => t switch
    {
        AbsenceType.SickLeave => 0,
        AbsenceType.Maternity => 1,
        AbsenceType.UnpaidLeave => 2,
        _ => 3,
    };
}
