using AccAI.Core.Documents;
using AccAI.Core.Entities;
using AccAI.Core.Validation;

namespace AccAI.Core.Payroll;

/// <summary>Computes one employee's payslip for a month.</summary>
public static class PayrollCalculator
{
    private static decimal R(decimal v) => DocumentCalculator.Round(v);

    /// <param name="absences">The employee's absences touching the month (and sick leaves that started earlier).</param>
    public static Payslip Calculate(Employee e, Company company, int year, int month, IEnumerable<Absence> absences, decimal bonus = 0)
    {
        var workingDays = WorkCalendar.WorkingDays(year, month);
        var monthEnd = new DateOnly(year, month, DateTime.DaysInMonth(year, month));
        var rates = PayrollRates.For(monthEnd);
        var list = absences.ToList();

        // The employer pays the first three working days of each sick leave (чл. 40, ал. 5 КСО).
        var employerSickDays = list.Where(a => a.Type == AbsenceType.SickLeave)
            .SelectMany(a => WorkingDaysBetween(a.From, a.To).Take(3)).ToHashSet();

        var p = new Payslip { EmployeeId = e.Id, WorkingDays = workingDays.Count, Bonus = bonus };
        foreach (var day in workingDays)
        {
            if (!e.IsActiveOn(day)) { p.DaysOutsideContract++; continue; }
            var absence = list.Where(a => a.From <= day && a.To >= day).OrderBy(a => Priority(a.Type)).FirstOrDefault();
            switch (absence?.Type)
            {
                case null: p.DaysWorked++; break;
                case AbsenceType.PaidLeave: p.PaidLeaveDays++; break;
                case AbsenceType.UnpaidLeave: p.UnpaidDays++; break;
                case AbsenceType.Maternity: p.MaternityDays++; break;
                case AbsenceType.SickLeave:
                    if (employerSickDays.Contains(day)) p.SickDaysEmployer++; else p.SickDaysNoi++;
                    break;
            }
        }

        var experiencePercent = Math.Floor(ExperienceYears(e, monthEnd)) * e.ExperiencePercentPerYear;
        var daily = workingDays.Count == 0 ? 0 : e.BaseSalary / workingDays.Count;
        var dailyWithExperience = daily * (1 + experiencePercent / 100m);

        p.BasePay = R(daily * p.DaysWorked);
        p.ExperiencePay = R(p.BasePay * experiencePercent / 100m);
        p.LeavePay = R(dailyWithExperience * p.PaidLeaveDays);
        p.SickPay = R(dailyWithExperience * p.SickDaysEmployer * rates.EmployerSickPayPercent / 100m);
        p.Gross = p.BasePay + p.ExperiencePay + p.LeavePay + p.SickPay + p.Bonus;

        // The employer's sick pay carries no contributions; the cap applies to the month.
        p.InsurableIncome = Math.Min(p.Gross - p.SickPay, rates.MaxInsurableIncome);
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
        p.ErAccident = R(b * company.AccidentRate / 100m);
        p.ErGuarantee = R(b * rates.ErGuarantee / 100m);
        p.EeHealth = R(b * rates.EeHealth / 100m);
        p.ErHealth = R(b * rates.ErHealth / 100m);

        p.TaxableIncome = p.Gross - p.EmployeeContributions;
        p.IncomeTax = R(Math.Max(p.TaxableIncome, 0) * rates.IncomeTax / 100m);
        p.Net = p.Gross - p.EmployeeContributions - p.IncomeTax;
        return p;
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
