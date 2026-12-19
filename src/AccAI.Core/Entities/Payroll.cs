namespace AccAI.Core.Entities;

/// <summary>An employee under a labour contract (трудов договор).</summary>
public class Employee
{
    public int Id { get; set; }
    public int CompanyId { get; set; }
    public string FirstName { get; set; } = "";
    public string MiddleName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string Egn { get; set; } = "";
    public string Position { get; set; } = "";
    /// <summary>Код по НКПД (8 digits).</summary>
    public string NkpdCode { get; set; } = "";
    public string ContractNumber { get; set; } = "";
    public DateOnly StartDate { get; set; }
    public DateOnly? EndDate { get; set; }
    /// <summary>Gross monthly salary for full-time work.</summary>
    public decimal BaseSalary { get; set; }
    /// <summary>Hours per working day: 8 for full time, fewer for part time.</summary>
    public int HoursPerDay { get; set; } = 8;
    /// <summary>Years of professional experience (трудов стаж) before joining.</summary>
    public decimal PriorExperienceYears { get; set; }
    /// <summary>Percent added per year of experience (клас прослужено време), at least 0.6.</summary>
    public decimal ExperiencePercentPerYear { get; set; } = 0.6m;
    /// <summary>Paid annual leave days per year (at least 20).</summary>
    public int AnnualLeaveDays { get; set; } = 20;
    public string? Iban { get; set; }
    public string Address { get; set; } = "";
    /// <summary>
    /// Minimum monthly insurable income (МОД) for full time, entered by the accountant from the applicable appendix of the
    /// State Social Security Budget Act for a period for which AccAI has no verified table. Used only when no table applies.
    /// </summary>
    public decimal? MinimumInsurableIncomeOverride { get; set; }
    /// <summary>Where the manual МОД comes from: act, appendix, КИД row and qualification group.</summary>
    public string? MinimumInsurableIncomeSource { get; set; }

    public string FullName => string.Join(" ", new[] { FirstName, MiddleName, LastName }.Where(s => !string.IsNullOrWhiteSpace(s)));
    public bool IsActiveOn(DateOnly d) => StartDate <= d && (EndDate is null || EndDate >= d);
}

public enum AbsenceType
{
    /// <summary>Платен годишен отпуск.</summary>
    PaidLeave,
    /// <summary>Неплатен отпуск.</summary>
    UnpaidLeave,
    /// <summary>Болничен (временна неработоспособност).</summary>
    SickLeave,
    /// <summary>Отпуск по майчинство / за отглеждане на дете.</summary>
    Maternity,
}

/// <summary>Reason for a sick-leave episode; the six-month service condition has statutory exceptions.</summary>
public enum SickLeaveReason
{
    /// <summary>Общо заболяване – изисква се осигурителен стаж за общо заболяване и майчинство.</summary>
    GeneralIllness,
    /// <summary>Трудова злополука – изискването за шест месеца не се прилага.</summary>
    WorkAccident,
    /// <summary>Професионална болест – изискването за шест месеца не се прилага.</summary>
    OccupationalDisease,
}

public class Absence
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }
    public Employee? Employee { get; set; }
    public AbsenceType Type { get; set; }
    public DateOnly From { get; set; }
    public DateOnly To { get; set; }
    /// <summary>Applies only when Type is SickLeave.</summary>
    public SickLeaveReason SickLeaveReason { get; set; } = SickLeaveReason.GeneralIllness;
    /// <summary>
    /// Verified full months of sickness-and-maternity insurance service as at the start of the
    /// continuous sick-leave episode. Enter from the person's insurance record, not general work seniority.
    /// </summary>
    public decimal? SicknessInsuranceServiceMonthsAtStart { get; set; }
    public string? Note { get; set; }
}

public enum PayrollStatus { Draft, Posted }

/// <summary>The payroll of one month.</summary>
public class PayrollRun
{
    public int Id { get; set; }
    public int CompanyId { get; set; }
    public int Year { get; set; }
    public int Month { get; set; }
    public PayrollStatus Status { get; set; }
    public int? JournalEntryId { get; set; }
    /// <summary>
    /// The normative parameters used for this calculation (JSON): period, rule codes, versions, values and source ids.
    /// Written at calculation time and never recomputed when a rule changes later.
    /// </summary>
    public string? RegulatoryBasis { get; set; }
    public List<Payslip> Payslips { get; set; } = new();
}

/// <summary>One employee's pay for a month (фиш), with everything Декларация образец 1 needs.</summary>
public class Payslip
{
    public int Id { get; set; }
    public int PayrollRunId { get; set; }
    public int EmployeeId { get; set; }
    public Employee? Employee { get; set; }

    public int WorkingDays { get; set; }       // работни дни в месеца
    public int DaysWorked { get; set; }
    public int PaidLeaveDays { get; set; }
    public int SickDaysEmployer { get; set; }  // first 2 working days per eligible incapacity episode
    public int SickDaysNoi { get; set; }       // paid by НОИ
    public int MaternityDays { get; set; }
    public int UnpaidDays { get; set; }
    public int DaysOutsideContract { get; set; }

    public decimal BasePay { get; set; }
    public decimal ExperiencePay { get; set; }
    public decimal LeavePay { get; set; }
    public decimal SickPay { get; set; }
    /// <summary>Bonuses and other insurable pay entered by hand.</summary>
    public decimal Bonus { get; set; }
    public decimal Gross { get; set; }

    public decimal InsurableIncome { get; set; }
    public decimal EePension { get; set; }
    public decimal EeUpf { get; set; }
    public decimal EeSickness { get; set; }
    public decimal EeUnemployment { get; set; }
    public decimal EeHealth { get; set; }
    public decimal ErPension { get; set; }
    public decimal ErUpf { get; set; }
    public decimal ErSickness { get; set; }
    public decimal ErUnemployment { get; set; }
    public decimal ErAccident { get; set; }
    public decimal ErGuarantee { get; set; }
    public decimal ErHealth { get; set; }

    public decimal TaxableIncome { get; set; }
    public decimal IncomeTax { get; set; }
    public decimal Net { get; set; }

    public decimal EmployeeContributions => EePension + EeUpf + EeSickness + EeUnemployment + EeHealth;
    public decimal EmployerContributions => ErPension + ErUpf + ErSickness + ErUnemployment + ErAccident + ErGuarantee + ErHealth;
}
