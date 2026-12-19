using AccAI.Core.Entities;
using AccAI.Core.Ledger;
using AccAI.Core.Nomenclatures;
using AccAI.Core.Payroll;
using AccAI.Core.Validation;
using C = AccAI.Core.Ledger.ChartOfAccountsTemplate.Codes;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Data.Services;

/// <summary>Per-employee row with the data of Декларация образец 1.</summary>
public sealed record D1Row(string Egn, string Name, int InsuredType, string Nkpd, int DaysInsured, int DaysSick, int DaysUnpaid,
    int DaysMaternity, int HoursWorked, decimal InsurableIncome, decimal SocialSecurity, decimal Health, decimal Upf,
    decimal Accident, decimal Guarantee, decimal Gross, decimal TaxableIncome, decimal IncomeTax, decimal Net);

/// <summary>Amounts to pay to НАП for the month (Декларация образец 6).</summary>
public sealed record D6Row(string Payment, decimal Amount);

public sealed record LeaveBalanceRow(string Employee, int Entitlement, int Used, int Remaining);

/// <summary>One employee's earnings in a preliminary (non-final) payroll; contributions, tax and net are not computed.</summary>
public sealed record PreliminaryPayslip(int EmployeeId, string Employee, Payslip Earnings, bool SickPayNotComputed);

/// <summary>
/// A preliminary payroll: only what the confirmed normative data allows (working days, absences, base pay, seniority,
/// leave pay, bonus, minimum wage check). It is never saved, cannot be posted and is not a payroll sheet.
/// </summary>
public sealed record PreliminaryPayroll(
    int Year, int Month, IReadOnlyList<PreliminaryPayslip> Rows,
    IReadOnlyList<string> NotComputed, IReadOnlyList<string> Warnings)
{
    public bool IsFinal => false;
    public const string Label = "НЕОКОНЧАТЕЛНО – предварително изчисление";
}

public class PayrollService(AccAIDbContext db, LedgerService ledger)
{
    // Employees

    public Task<List<Employee>> EmployeesAsync(int companyId) =>
        db.Set<Employee>().Where(e => e.CompanyId == companyId).OrderBy(e => e.LastName).ThenBy(e => e.FirstName).ToListAsync();

    /// <param name="asOf">The date the card's codes are checked for (today by default; tests pass a fixed date).</param>
    public async Task<Employee> SaveEmployeeAsync(Employee e, DateOnly? asOf = null)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(e.FirstName) || string.IsNullOrWhiteSpace(e.LastName)) errors.Add("Въведете име и фамилия.");
        if (!BulgarianIds.IsValidEgn(e.Egn)) errors.Add("Невалидно ЕГН.");
        if (e.BaseSalary <= 0) errors.Add("Въведете основна заплата.");
        if (e.HoursPerDay is < 1 or > 8) errors.Add("Работното време е от 1 до 8 часа на ден.");
        var today = asOf ?? DateOnly.FromDateTime(DateTime.Today);
        errors.AddRange(MinimumWageErrors(e, e.StartDate, today));
        var previous = e.Id == 0 ? null : await db.Set<Employee>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == e.Id);
        e.NkpdCode = new string((e.NkpdCode ?? "").Where(c => !char.IsWhiteSpace(c)).ToArray());
        // A new or changed НКПД code must be an occupation of the official list in force; an unchanged code of an existing
        // employee is not rewritten here (payroll refuses it until the accountant chooses a valid one).
        if (e.NkpdCode.Length > 0 && e.NkpdCode != previous?.NkpdCode)
        {
            var (_, _, nkpdError) = PayrollNormative.CheckOccupation(e.NkpdCode, NomenclatureCheckDate(e, today));
            if (nkpdError is not null) errors.Add(nkpdError);
        }
        if (!Enum.IsDefined(e.MinimumIncomePersonnel)) errors.Add("Невалидна категория персонал за минималния осигурителен доход.");
        var manualChanged = previous is null
            ? e.MinimumInsurableIncomeOverride is not null
            : previous.MinimumInsurableIncomeOverride != e.MinimumInsurableIncomeOverride || previous.MinimumInsurableIncomeLaw != e.MinimumInsurableIncomeLaw ||
              previous.MinimumInsurableIncomeAppendix != e.MinimumInsurableIncomeAppendix || previous.MinimumInsurableIncomeRow != e.MinimumInsurableIncomeRow ||
              previous.MinimumInsurableIncomeActivityCode != e.MinimumInsurableIncomeActivityCode || previous.MinimumInsurableIncomeGroup != e.MinimumInsurableIncomeGroup;
        static string? T(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
        e.MinimumInsurableIncomeSource = T(e.MinimumInsurableIncomeSource);
        e.MinimumInsurableIncomeLaw = T(e.MinimumInsurableIncomeLaw);
        e.MinimumInsurableIncomeAppendix = T(e.MinimumInsurableIncomeAppendix);
        e.MinimumInsurableIncomeActivityCode = T(e.MinimumInsurableIncomeActivityCode) is { } mk ? CompanyService.NormalizeActivity(mk) : null;
        if (e.MinimumInsurableIncomeOverride is not null && manualChanged)
        {
            // A typed МОД is accepted only as an exact transcription of the official cell for the period (row, КИД, group,
            // amount); it is recorded for the audit trail but the calculation always reads the table.
            var checkDate = NomenclatureCheckDate(e, today);
            var companyActivity = await db.Companies.Where(c => c.Id == e.CompanyId).Select(c => c.ActivityCode).SingleOrDefaultAsync();
            int? group = null;
            try { group = PayrollNormative.CheckOccupation(e.NkpdCode, checkDate).Group; } catch (RegulatoryDataMissingException) { }
            errors.AddRange(ManualMinimumIncome.Validate(e, companyActivity, group, checkDate));
        }
        else if (e.MinimumInsurableIncomeOverride is null)
        {
            e.MinimumInsurableIncomeLaw = e.MinimumInsurableIncomeAppendix = e.MinimumInsurableIncomeActivityCode = null;
            e.MinimumInsurableIncomeRow = e.MinimumInsurableIncomeGroup = null;
        }
        if (e.ExperiencePercentPerYear < 0.6m) errors.Add("Процентът за трудов стаж е поне 0,6% на година.");
        if (e.AnnualLeaveDays < 20) errors.Add("Платеният годишен отпуск е поне 20 дни.");
        if (e.EndDate is { } end && end < e.StartDate) errors.Add("Датата на прекратяване е преди датата на постъпване.");
        if (await db.Set<Employee>().AnyAsync(x => x.Id != e.Id && x.CompanyId == e.CompanyId && x.Egn == e.Egn && x.EndDate == null && e.EndDate == null))
            errors.Add("Служител с това ЕГН вече има действащ договор.");
        if (errors.Count > 0) throw new ValidationFailedException(errors);

        if (manualChanged && e.MinimumInsurableIncomeOverride is not null)
        {
            e.MinimumInsurableIncomeEnteredBy = db.CurrentUserName;
            e.MinimumInsurableIncomeEnteredAt = DateTime.UtcNow;
        }
        else if (e.MinimumInsurableIncomeOverride is null)
        {
            e.MinimumInsurableIncomeEnteredBy = null;
            e.MinimumInsurableIncomeEnteredAt = null;
        }
        if (e.Id == 0) db.Add(e); else db.Update(e);
        await db.SaveChangesAsync();
        if (manualChanged)
        {
            var companyOffice = await db.Companies.Where(c => c.Id == e.CompanyId).Select(c => c.OfficeId).SingleOrDefaultAsync();
            db.AuditLog.Add(new AuditEntry
            {
                TimestampUtc = DateTime.UtcNow, UserName = db.CurrentUserName, OfficeId = companyOffice, CompanyId = e.CompanyId,
                EntityType = nameof(Employee), EntityId = e.Id.ToString(),
                Action = e.MinimumInsurableIncomeOverride is null ? "ManualMinimumInsurableIncomeRemoved" : "ManualMinimumInsurableIncomeSet",
                Changes = System.Text.Json.JsonSerializer.Serialize(new
                {
                    e.MinimumInsurableIncomeOverride, e.MinimumInsurableIncomeLaw, e.MinimumInsurableIncomeAppendix, e.MinimumInsurableIncomeRow,
                    e.MinimumInsurableIncomeActivityCode, e.MinimumInsurableIncomeGroup, e.MinimumInsurableIncomeSource,
                    Previous = previous is null ? null : new
                    {
                        previous.MinimumInsurableIncomeOverride, previous.MinimumInsurableIncomeLaw, previous.MinimumInsurableIncomeAppendix,
                        previous.MinimumInsurableIncomeRow, previous.MinimumInsurableIncomeActivityCode, previous.MinimumInsurableIncomeGroup,
                    },
                    CheckedFor = today,
                }),
            });
            await db.SaveChangesAsync();
        }
        return e;
    }

    /// <summary>The date a code of the employee card is checked for: today, kept within the contract period.</summary>
    private static DateOnly NomenclatureCheckDate(Employee e, DateOnly today)
    {
        var d = today < e.StartDate ? e.StartDate : today;
        return e.EndDate is { } end && d > end ? end : d;
    }

    /// <summary>
    /// The full-time salary must not be below the minimum wage in force when the contract starts, nor below the one
    /// in force today while the contract runs. Part-time pay is BaseSalary prorated by hours, so the same check applies.
    /// </summary>
    internal static List<string> MinimumWageErrors(Employee e, DateOnly start, DateOnly today)
    {
        var errors = new List<string>();
        var dates = new List<DateOnly> { start };
        if (today > start && e.IsActiveOn(today)) dates.Add(today);
        foreach (var date in dates)
        {
            MinimumWage wage;
            try { wage = MinimumWage.For(date); }
            catch (RegulatoryDataMissingException ex)
            {
                // A contract starting in an unsupported period cannot be checked; today's date outside the table is not the user's fault.
                if (date == start) errors.Add(ex.Message);
                continue;
            }
            if (e.BaseSalary < wage.Monthly)
                errors.Add($"Основната месечна заплата за пълно работно време ({e.BaseSalary:N2}) е под минималната работна заплата " +
                           $"{wage.Monthly:N2} евро, в сила от {wage.ValidFrom:dd.MM.yyyy} г. ({wage.Source}). За непълно работно време " +
                           "въведете заплатата за пълно време – AccAI я пропорционира по часове.");
        }
        return errors.Distinct().ToList();
    }

    /// <summary>Runs code that reads normative tables and turns a missing table into a message for the user.</summary>
    private static T Normative<T>(Func<T> read)
    {
        try { return read(); }
        catch (RegulatoryDataMissingException ex) { throw new ValidationFailedException(new[] { ex.Message }); }
    }

    // Absences

    public Task<List<Absence>> AbsencesAsync(int companyId, int year) =>
        db.Set<Absence>().Include(a => a.Employee)
            .Where(a => a.Employee!.CompanyId == companyId && a.From.Year <= year && a.To.Year >= year)
            .OrderByDescending(a => a.From).ToListAsync();

    public async Task<Absence> SaveAbsenceAsync(Absence a)
    {
        var errors = new List<string>();
        if (a.EmployeeId == 0) errors.Add("Изберете служител.");
        if (a.To < a.From) errors.Add("Крайната дата е преди началната.");
        if (a.Type == AbsenceType.SickLeave)
        {
            // Continuation certificates in an uninterrupted episode inherit the reason and the
            // verified service basis from the first record; do not ask users to re-enter it.
            var previousEpisode = await db.Set<Absence>()
                .Where(x => x.EmployeeId == a.EmployeeId && x.Type == AbsenceType.SickLeave && x.Id != a.Id &&
                            x.From < a.From && x.To.AddDays(1) >= a.From)
                .OrderBy(x => x.From).FirstOrDefaultAsync();
            if (previousEpisode is not null)
            {
                a.SickLeaveReason = previousEpisode.SickLeaveReason;
                a.SicknessInsuranceServiceMonthsAtStart = previousEpisode.SicknessInsuranceServiceMonthsAtStart;
            }

            if (!Enum.IsDefined(typeof(SickLeaveReason), a.SickLeaveReason))
                errors.Add("Изберете валидна причина за болничния.");
            if (a.SicknessInsuranceServiceMonthsAtStart is < 0m or > 600m)
                errors.Add("Осигурителният стаж за общо заболяване и майчинство трябва да е от 0 до 600 месеца.");
            if (a.SickLeaveReason == SickLeaveReason.GeneralIllness && a.SicknessInsuranceServiceMonthsAtStart is null && a.EmployeeId != 0)
            {
                var employee = await db.Set<Employee>().SingleAsync(e => e.Id == a.EmployeeId);
                var birthDate = BulgarianIds.BirthDateFromEgn(employee.Egn);
                var isMinor = birthDate is { } dob && dob.AddYears(18) > a.From;
                if (!isMinor)
                    errors.Add("За болничен поради общо заболяване въведете потвърдения осигурителен стаж (включително пропорционалния стаж при непълно работно време) към началото на болничната поредица.");
            }
        }
        else
        {
            a.SickLeaveReason = SickLeaveReason.GeneralIllness;
            a.SicknessInsuranceServiceMonthsAtStart = null;
        }
        if (await db.Set<Absence>().AnyAsync(x => x.Id != a.Id && x.EmployeeId == a.EmployeeId && x.From <= a.To && x.To >= a.From))
            errors.Add("Отсъствието се застъпва с друго отсъствие на служителя.");
        if (await IsMonthPostedAsync(a.EmployeeId, a.From, a.To))
            errors.Add("Заплатите за този период вече са осчетоводени.");
        if (a.Type == AbsenceType.PaidLeave && a.EmployeeId != 0)
        {
            var emp = await db.Set<Employee>().SingleAsync(e => e.Id == a.EmployeeId);
            var used = await UsedLeaveDaysAsync(a.EmployeeId, a.From.Year, a.Id);
            var wanted = WorkingDaysCount(a.From, a.To);
            if (used + wanted > emp.AnnualLeaveDays * 2)
                errors.Add("Отпускът надвишава полагаемия за годината и неизползвания от предходната.");
        }
        if (errors.Count > 0) throw new ValidationFailedException(errors);
        if (a.Id == 0) db.Add(a); else db.Update(a);
        await db.SaveChangesAsync();
        return a;
    }

    public async Task DeleteAbsenceAsync(int id)
    {
        var a = await db.Set<Absence>().SingleAsync(x => x.Id == id);
        if (await IsMonthPostedAsync(a.EmployeeId, a.From, a.To))
            throw new ValidationFailedException(new[] { "Заплатите за този период вече са осчетоводени." });
        db.Remove(a);
        await db.SaveChangesAsync();
    }

    public async Task<List<LeaveBalanceRow>> LeaveBalancesAsync(int companyId, int year)
    {
        var result = new List<LeaveBalanceRow>();
        foreach (var e in await EmployeesAsync(companyId))
        {
            if (!(e.StartDate.Year <= year && (e.EndDate is null || e.EndDate.Value.Year >= year))) continue;
            var used = await UsedLeaveDaysAsync(e.Id, year);
            result.Add(new LeaveBalanceRow(e.FullName, e.AnnualLeaveDays, used, e.AnnualLeaveDays - used));
        }
        return result;
    }

    private async Task<int> UsedLeaveDaysAsync(int employeeId, int year, int exceptId = 0)
    {
        var leaves = await db.Set<Absence>().Where(a => a.EmployeeId == employeeId && a.Id != exceptId && a.Type == AbsenceType.PaidLeave &&
                                                       a.From.Year <= year && a.To.Year >= year).ToListAsync();
        var start = new DateOnly(year, 1, 1);
        var end = new DateOnly(year, 12, 31);
        return leaves.Sum(a => WorkingDaysCount(a.From < start ? start : a.From, a.To > end ? end : a.To));
    }

    private static int WorkingDaysCount(DateOnly from, DateOnly to)
    {
        int n = 0;
        for (var d = from; d <= to; d = d.AddDays(1)) if (WorkCalendar.IsWorkingDay(d)) n++;
        return n;
    }

    private async Task<bool> IsMonthPostedAsync(int employeeId, DateOnly from, DateOnly to)
    {
        var companyId = await db.Set<Employee>().Where(e => e.Id == employeeId).Select(e => e.CompanyId).SingleOrDefaultAsync();
        var runs = await db.Set<PayrollRun>().Where(r => r.CompanyId == companyId && r.Status == PayrollStatus.Posted).ToListAsync();
        return runs.Any(r => new DateOnly(r.Year, r.Month, 1) <= to && new DateOnly(r.Year, r.Month, 1).AddMonths(1) > from);
    }

    // Payroll

    public Task<PayrollRun?> RunAsync(int companyId, int year, int month) =>
        db.Set<PayrollRun>().Include(r => r.Payslips).ThenInclude(p => p.Employee)
            .SingleOrDefaultAsync(r => r.CompanyId == companyId && r.Year == year && r.Month == month);

    /// <summary>Calculates (or recalculates) the month's payroll as a draft. Bonuses are by employee id.</summary>
    public async Task<PayrollRun> CalculateAsync(int companyId, int year, int month, IReadOnlyDictionary<int, decimal>? bonuses = null)
    {
        var company = await db.Companies.SingleAsync(c => c.Id == companyId);
        var run = await RunAsync(companyId, year, month);
        if (run is { Status: PayrollStatus.Posted })
            throw new ValidationFailedException(new[] { "Заплатите за месеца са осчетоводени. Сторнирайте ги, за да ги преизчислите." });

        var start = new DateOnly(year, month, 1);
        var end = start.AddMonths(1).AddDays(-1);
        var employees = await db.Set<Employee>()
            .Where(e => e.CompanyId == companyId && e.StartDate <= end && (e.EndDate == null || e.EndDate >= start)).ToListAsync();
        // Load every earlier sick-leave certificate so a continuation cannot reset the employer-paid days.
        // For all other absence types, only the current payroll period is needed.
        var absences = await db.Set<Absence>()
            .Where(a => a.Employee!.CompanyId == companyId && a.From <= end &&
                        (a.To >= start || a.Type == AbsenceType.SickLeave))
            .ToListAsync();

        // Validate before mutating an existing draft. A failed eligibility check must not delete its payslips.
        foreach (var e in employees)
            ValidateSickLeaveEligibility(e, absences.Where(a => a.EmployeeId == e.Id).ToList(), start, end);

        // Normative data for the period: rates, minimum wage and minimum insurable income. Nothing falls back to another year.
        // The values come from the versioned rule store (approved, active versions for this period), backed by the
        // verified static tables; the versions used are stored with the run.
        var normative = new List<string>();
        var engine = new AccAI.Data.Regulatory.RegulatoryRuleEngine(db);
        AccAI.Data.Regulatory.ResolvedPayrollRates? resolved = null;
        try { resolved = await engine.PayrollRatesForAsync(end); } catch (RegulatoryDataMissingException ex) { normative.Add(ex.Message); }
        MinimumWage? wage = null;
        try { wage = (await engine.MinimumWageForAsync(start)).Wage; } catch (RegulatoryDataMissingException ex) { normative.Add(ex.Message); }
        // The official nomenclatures and tables for the month must be loaded and approved in this installation.
        normative.AddRange(await new AccAI.Data.Regulatory.NomenclatureService(db).PayrollBlockersAsync(end));
        var bases = new Dictionary<int, PayrollNormativeBasis>();
        foreach (var e in employees)
        {
            if (wage is not null && e.BaseSalary < wage.Monthly)
                normative.Add($"{e.FullName}: основната заплата за пълно работно време {e.BaseSalary:N2} е под минималната работна заплата " +
                              $"{wage.Monthly:N2} евро, в сила от {wage.ValidFrom:dd.MM.yyyy} г. Актуализирайте договора (допълнително споразумение).");
            var (basis, errors) = PayrollNormative.TryResolve(company, e, end);
            if (basis is null) normative.AddRange(errors); else bases[e.Id] = basis;
        }
        if (normative.Count > 0) throw new ValidationFailedException(normative.Distinct().ToList());

        var history = await db.Set<PayrollRun>().Include(r => r.Payslips)
            .Where(r => r.CompanyId == companyId && r.Status == PayrollStatus.Posted &&
                        (r.Year < year || (r.Year == year && r.Month < month)))
            .OrderBy(r => r.Year).ThenBy(r => r.Month).ToListAsync();

        var keep = run?.Payslips.ToDictionary(p => p.EmployeeId, p => p.Bonus) ?? new Dictionary<int, decimal>();
        if (run is null)
        {
            run = new PayrollRun { CompanyId = companyId, Year = year, Month = month };
            db.Add(run);
        }
        run.RegulatoryBasis = resolved!.ToBasisJson(year, month, NormativeBasisJson(bases.Values));
        var undecided = new List<string>();
        db.RemoveRange(run.Payslips);
        run.Payslips.Clear();

        foreach (var e in employees.OrderBy(e => e.LastName))
        {
            var bonus = bonuses?.GetValueOrDefault(e.Id) ?? keep.GetValueOrDefault(e.Id);
            var employeeAbsences = absences.Where(a => a.EmployeeId == e.Id).ToList();
            var leaveBases = BuildPaidLeaveDailyBases(e, employeeAbsences, history, start, end);
            var sickBases = BuildSickLeaveDailyBases(e, employeeAbsences, bonus, year, month);
            var slip = PayrollCalculator.Calculate(e, company, year, month, employeeAbsences, bonus, leaveBases, sickBases, resolved!.Rates, bases[e.Id]);
            if (UnresolvedFloor(e, slip, bases[e.Id], wage!) is { } unresolved) undecided.Add(unresolved);
            slip.Employee = e;
            run.Payslips.Add(slip);
        }
        if (undecided.Count > 0) throw new ValidationFailedException(undecided);
        await db.SaveChangesAsync();
        return run;
    }

    /// <summary>
    /// The two floors of the insurable income that the primary sources leave open (docs/PAYROLL_NORMATIVE_AUDIT_2026.md):
    /// the minimum wage as floor when the appendix sets no МОД, prorated or not for part-time work and incomplete months,
    /// and the floor of a budget enterprise (none, or the minimum wage). The payroll stops only when the open question
    /// changes the result, i.e. when the gross pay is below the full minimum wage; otherwise both readings give the gross.
    /// </summary>
    internal static string? UnresolvedFloor(Employee e, Payslip slip, PayrollNormativeBasis basis, MinimumWage wage)
    {
        if (slip.Gross >= wage.Monthly) return null;
        var prorated = e.HoursPerDay < 8 || slip.DaysWorked + slip.PaidLeaveDays + slip.SickDaysEmployer < slip.WorkingDays;
        return basis.MinimumIncomeRule switch
        {
            MinimumIncomeRule.MinimumWageNoMod when prorated =>
                $"{e.FullName}: приложението към ЗБДОО не определя МОД за дейността и групата, затова долната граница е МРЗ {wage.Monthly:0.00} € " +
                "(чл. 6, ал. 3 КСО). При непълно работно време или непълен месец законът не казва дали МРЗ се пропорционира, а брутното " +
                $"възнаграждение {slip.Gross:0.00} € е под МРЗ. Изчислението е спряно до правно потвърждение.",
            MinimumIncomeRule.BudgetEnterprise =>
                $"{e.FullName}: бюджетно предприятие, брутното възнаграждение {slip.Gross:0.00} € е под МРЗ {wage.Monthly:0.00} €. " +
                "Не е установено дали МРЗ е долна граница на осигурителния доход (чл. 6, ал. 3 КСО и бележка 4 към приложение № 1/1А на ЗБДОО). " +
                "Изчислението е спряно до правно потвърждение.",
            _ => null,
        };
    }

    /// <summary>The nomenclatures, tables and rows used for each employee, as stored with the payroll run.</summary>
    internal static object NormativeBasisJson(IEnumerable<PayrollNormativeBasis> bases)
    {
        var list = bases.ToList();
        return new
        {
            datasets = NomenclatureCatalog.Manifests
                .Where(m => list.Count > 0 && m.Covers(list[0].Date))
                .Select(m => new { kind = m.Kind, version = m.Version, source = m.SourceUrl, originalFile = m.OriginalFileName, originalSha256 = m.OriginalSha256, datasetSha256 = m.DatasetSha256 }),
            employees = list.Select(b => new
            {
                kid = b.Activity.Code, kidName = b.Activity.Name, nkpd = b.Occupation.Code, nkpdName = b.Occupation.Name, group = b.QualificationGroup,
                minimumInsurableIncome = b.MinimumInsurableIncome, minimumInsurableIncomeRow = b.MinimumInsurableIncomeRow,
                minimumInsurableIncomeManual = b.MinimumInsurableIncomeManual, minimumInsurableIncomeSource = b.MinimumInsurableIncomeSource,
                accidentRate = b.AccidentRate, accidentRateRow = b.AccidentRateRow, accidentRateManual = b.AccidentRateManual, accidentRateSource = b.AccidentRateSource,
                warnings = b.Warnings,
            }),
        };
    }

    /// <summary>Warnings of the stored normative basis of a run (manual МОД or ТЗПБ), for the payroll screen.</summary>
    public static IReadOnlyList<string> BasisWarnings(PayrollRun run)
    {
        if (string.IsNullOrEmpty(run.RegulatoryBasis)) return [];
        using var doc = System.Text.Json.JsonDocument.Parse(run.RegulatoryBasis);
        if (!doc.RootElement.TryGetProperty("nomenclature", out var n) || !n.TryGetProperty("employees", out var emps)) return [];
        return emps.EnumerateArray().SelectMany(e => e.GetProperty("warnings").EnumerateArray().Select(w => w.GetString() ?? "")).Distinct().ToList();
    }

    /// <summary>
    /// Preliminary calculation for a month whose payroll cannot be calculated yet (for example 2027 before the
    /// social security budget act is promulgated). Uses only confirmed data, writes nothing to the database and
    /// never copies rates from another year. Contributions, insurable income, tax and net are listed as not computed.
    /// </summary>
    public async Task<PreliminaryPayroll> PreliminaryAsync(int companyId, int year, int month, IReadOnlyDictionary<int, decimal>? bonuses = null)
    {
        var start = new DateOnly(year, month, 1);
        var end = start.AddMonths(1).AddDays(-1);
        var employees = await db.Set<Employee>().AsNoTracking()
            .Where(e => e.CompanyId == companyId && e.StartDate <= end && (e.EndDate == null || e.EndDate >= start)).ToListAsync();
        var absences = await db.Set<Absence>().AsNoTracking()
            .Where(a => a.Employee!.CompanyId == companyId && a.From <= end && (a.To >= start || a.Type == AbsenceType.SickLeave))
            .ToListAsync();
        var history = await db.Set<PayrollRun>().AsNoTracking().Include(r => r.Payslips)
            .Where(r => r.CompanyId == companyId && r.Status == PayrollStatus.Posted &&
                        (r.Year < year || (r.Year == year && r.Month < month)))
            .OrderBy(r => r.Year).ThenBy(r => r.Month).ToListAsync();

        var notComputed = new List<string>();
        var warnings = new List<string>();
        PayrollRates? rates = null;
        try { rates = PayrollRates.For(end); }
        catch (RegulatoryDataMissingException ex)
        {
            notComputed.Add("Осигурителен доход, осигуровки, ДДФЛ, нето и болничните за сметка на работодателя не са изчислени: " + ex.Message);
        }
        try
        {
            var wage = MinimumWage.For(start);
            foreach (var e in employees.Where(e => e.BaseSalary < wage.Monthly))
                warnings.Add($"{e.FullName}: основната заплата {e.BaseSalary:N2} е под минималната работна заплата {wage.Monthly:N2} евро от {wage.ValidFrom:dd.MM.yyyy} г.");
        }
        catch (RegulatoryDataMissingException ex) { notComputed.Add("Проверката за минимална работна заплата не е извършена: " + ex.Message); }

        var rows = new List<PreliminaryPayslip>();
        foreach (var e in employees.OrderBy(e => e.LastName))
        {
            var bonus = bonuses?.GetValueOrDefault(e.Id) ?? 0m;
            var own = absences.Where(a => a.EmployeeId == e.Id).ToList();
            var leaveBases = BuildPaidLeaveDailyBases(e, own, history, start, end);
            var sickBases = BuildSickLeaveDailyBases(e, own, bonus, year, month);
            var slip = PayrollCalculator.Earnings(e, year, month, own, bonus, leaveBases, sickBases, rates?.EmployerSickPayPercent);
            rows.Add(new PreliminaryPayslip(e.Id, e.FullName, slip, rates is null && slip.SickDaysEmployer > 0));
        }
        return new PreliminaryPayroll(year, month, rows, notComputed, warnings);
    }

    /// <summary>
    /// Requires verified insurance service for general-illness episodes. Six months are not required
    /// for persons under 18 or for work accidents / occupational diseases.
    /// </summary>
    private static void ValidateSickLeaveEligibility(Employee employee, IReadOnlyCollection<Absence> absences, DateOnly monthStart, DateOnly monthEnd)
    {
        var errors = new List<string>();
        var birthDate = BulgarianIds.BirthDateFromEgn(employee.Egn);
        var isMinorAt = (DateOnly date) => birthDate is { } dob && dob.AddYears(18) > date;

        foreach (var episode in PayrollCalculator.SickEpisodes(absences).Where(e => e.From <= monthEnd && e.To >= monthStart))
        {
            var first = absences.Where(a => a.Type == AbsenceType.SickLeave && a.From == episode.From)
                .OrderBy(a => a.Id).FirstOrDefault();
            if (first is null || first.SickLeaveReason != SickLeaveReason.GeneralIllness || isMinorAt(episode.From))
                continue;

            if (first.SicknessInsuranceServiceMonthsAtStart is null)
            {
                errors.Add($"{employee.FullName}: липсва потвърден осигурителен стаж за общо заболяване и майчинство към началото на болничния.");
            }
            else if (first.SicknessInsuranceServiceMonthsAtStart < 6)
            {
                errors.Add($"{employee.FullName}: стажът за общо заболяване и майчинство е под 6 месеца. Автоматичното третиране на дните и придобиване на право в хода на болничния не се поддържат; проверете осигурителната история и коригирайте данните преди изчисление.");
            }
        }

        if (errors.Count > 0) throw new ValidationFailedException(errors);
    }

    private async Task EnsureSickLeaveEligibilityAsync(int companyId, int year, int month)
    {
        var start = new DateOnly(year, month, 1);
        var end = start.AddMonths(1).AddDays(-1);
        var employees = await db.Set<Employee>()
            .Where(e => e.CompanyId == companyId && e.StartDate <= end && (e.EndDate == null || e.EndDate >= start))
            .ToListAsync();
        var absences = await db.Set<Absence>()
            .Where(a => a.Employee!.CompanyId == companyId && a.From <= end &&
                        (a.To >= start || a.Type == AbsenceType.SickLeave))
            .ToListAsync();
        foreach (var employee in employees)
            ValidateSickLeaveEligibility(employee, absences.Where(a => a.EmployeeId == employee.Id).ToList(), start, end);
    }

    /// <summary>
    /// Posts the month: Dt 604 / Ct 421 gross; Dt 421 / Ct 4611, 4612, 4613, 454 for the employees' contributions and tax;
    /// Dt 605 / Ct 4611, 4612, 4613 for the employer's contributions.
    /// </summary>
    public async Task<PayrollRun> PostAsync(int runId)
    {
        var period = await db.Set<PayrollRun>().Where(r => r.Id == runId)
            .Select(r => new { r.CompanyId, r.Year, r.Month }).SingleAsync();
        await EnsureUnpaidLeaveHealthDataAsync(period.CompanyId, period.Year, period.Month);
        await EnsureSickLeaveEligibilityAsync(period.CompanyId, period.Year, period.Month);
        await using var tx = await db.Database.BeginTransactionAsync();
        var run = await db.Set<PayrollRun>().Include(r => r.Payslips).SingleAsync(r => r.Id == runId);
        if (run.Status == PayrollStatus.Posted) throw new ValidationFailedException(new[] { "Заплатите вече са осчетоводени." });
        if (run.Payslips.Count == 0) throw new ValidationFailedException(new[] { "Няма служители за месеца." });
        var acc = await EnsureAccountsAsync(run.CompanyId);
        var s = run.Payslips;

        decimal gross = s.Sum(p => p.Gross);
        decimal eeSocial = s.Sum(p => p.EePension + p.EeSickness + p.EeUnemployment);
        decimal eeHealth = s.Sum(p => p.EeHealth), eeUpf = s.Sum(p => p.EeUpf), tax = s.Sum(p => p.IncomeTax);
        decimal erSocial = s.Sum(p => p.ErPension + p.ErSickness + p.ErUnemployment + p.ErAccident + p.ErGuarantee);
        decimal erHealth = s.Sum(p => p.ErHealth), erUpf = s.Sum(p => p.ErUpf);

        var lines = new List<JournalLine>();
        void Add(string dr, string cr, decimal amount)
        {
            if (amount == 0) return;
            lines.Add(new JournalLine { AccountId = acc[dr], Debit = amount });
            lines.Add(new JournalLine { AccountId = acc[cr], Credit = amount });
        }

        Add(C.Salaries, C.Staff, gross);
        Add(C.Staff, C.SocialSecurity, eeSocial);
        Add(C.Staff, C.HealthInsurance, eeHealth);
        Add(C.Staff, C.SupplementaryPension, eeUpf);
        Add(C.Staff, C.PersonalIncomeTax, tax);
        Add(C.SocialCosts, C.SocialSecurity, erSocial);
        Add(C.SocialCosts, C.HealthInsurance, erHealth);
        Add(C.SocialCosts, C.SupplementaryPension, erUpf);

        var date = new DateOnly(run.Year, run.Month, 1).AddMonths(1).AddDays(-1);
        var entry = await ledger.PostAsync(new JournalEntry
        {
            CompanyId = run.CompanyId, Date = date, Description = $"Начисляване на заплати {run.Month:D2}.{run.Year}", Lines = lines,
        });
        run.JournalEntryId = entry.Id;
        run.Status = PayrollStatus.Posted;
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return run;
    }

    /// <summary>Reverses a posted payroll so it can be recalculated.</summary>
    public async Task UnpostAsync(int runId)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        var run = await db.Set<PayrollRun>().SingleAsync(r => r.Id == runId);
        if (run.Status != PayrollStatus.Posted || run.JournalEntryId is null) return;
        var date = new DateOnly(run.Year, run.Month, 1).AddMonths(1).AddDays(-1);
        await ledger.ReverseAsync(run.JournalEntryId.Value, date, "Преизчисляване на заплати");
        run.JournalEntryId = null;
        run.Status = PayrollStatus.Draft;
        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }

    // Declarations

    private Dictionary<DateOnly, decimal> BuildPaidLeaveDailyBases(
        Employee employee, IReadOnlyCollection<Absence> absences, IReadOnlyCollection<PayrollRun> history,
        DateOnly monthStart, DateOnly monthEnd)
    {
        var result = new Dictionary<DateOnly, decimal>();
        var currentWorkingDays = WorkCalendar.WorkingDays(monthStart.Year, monthStart.Month).Count;
        if (currentWorkingDays == 0) return result;

        foreach (var absence in absences.Where(a => a.Type == AbsenceType.PaidLeave && a.From <= monthEnd && a.To >= monthStart))
        {
            // The leave basis is fixed by the last qualifying month before the leave episode began.
            var leaveStartMonth = new DateOnly(absence.From.Year, absence.From.Month, 1);
            var baseRun = history.Where(r => new DateOnly(r.Year, r.Month, 1) < leaveStartMonth)
                .OrderByDescending(r => r.Year).ThenByDescending(r => r.Month)
                .SelectMany(r => r.Payslips.Where(p => p.EmployeeId == employee.Id && p.DaysWorked >= 10 && p.WorkingDays > 0)
                    .Select(p => (Run: r, Slip: p)))
                .FirstOrDefault();

            decimal dailyBasis;
            if (baseRun.Slip is { } prior)
            {
                // NСОРЗ art. 17–18: gross remuneration in the last qualifying prior month,
                // divided by actual worked days, then adjusted by the base/current working-day ratio.
                var baseGross = prior.BasePay + prior.ExperiencePay + prior.LeavePay + prior.Bonus;
                var average = baseGross / prior.DaysWorked;
                dailyBasis = average * prior.WorkingDays / currentWorkingDays;
            }
            else
            {
                // No qualifying archived payroll exists (new employee or imported history absent):
                // use the agreed monthly salary and permanent seniority supplement as a transparent fallback.
                var exp = Math.Floor(PayrollCalculator.ExperienceYears(employee, monthEnd)) * employee.ExperiencePercentPerYear;
                dailyBasis = employee.BaseSalary * employee.HoursPerDay / 8m / currentWorkingDays * (1 + exp / 100m);
            }

            var from = absence.From < monthStart ? monthStart : absence.From;
            var to = absence.To > monthEnd ? monthEnd : absence.To;
            for (var day = from; day <= to; day = day.AddDays(1))
                if (WorkCalendar.IsWorkingDay(day)) result[day] = dailyBasis;
        }
        return result;
    }

    private static Dictionary<DateOnly, decimal> BuildSickLeaveDailyBases(
        Employee employee, IReadOnlyCollection<Absence> absences, decimal bonus, int year, int month)
    {
        var result = new Dictionary<DateOnly, decimal>();
        var workingDays = WorkCalendar.WorkingDays(year, month);
        if (workingDays.Count == 0) return result;
        var monthEnd = new DateOnly(year, month, DateTime.DaysInMonth(year, month));
        var experience = Math.Floor(PayrollCalculator.ExperienceYears(employee, monthEnd)) * employee.ExperiencePercentPerYear;
        // The entity currently stores only fixed salary, seniority and an insurable monthly bonus.
        // Distribute the known gross monthly components over the month's working days; richer variable
        // remuneration types require their own payroll components and supporting source records.
        var daily = employee.BaseSalary * employee.HoursPerDay / 8m / workingDays.Count * (1 + experience / 100m) +
                    bonus / workingDays.Count;
        var monthStart = new DateOnly(year, month, 1);
        foreach (var episode in PayrollCalculator.SickEpisodes(absences))
        {
            var paidDaysRemaining = 2;
            var through = episode.To < monthEnd ? episode.To : monthEnd;
            for (var day = episode.From; day <= through && paidDaysRemaining > 0; day = day.AddDays(1))
            {
                if (!WorkCalendar.IsWorkingDay(day)) continue;
                if (day >= monthStart) result[day] = daily;
                paidDaysRemaining--;
            }
        }
        return result;
    }

    /// <summary>
    /// Counts unpaid-leave working days in the calendar year through the selected month.
    /// Up to 30 are reported as counted towards service; the remainder are reported separately.
    /// </summary>
    public async Task<(int Counted, int NotCounted)> UnpaidLeaveDaysForMonthAsync(int employeeId, int year, int month)
    {
        var monthStart = new DateOnly(year, month, 1);
        var monthEnd = monthStart.AddMonths(1).AddDays(-1);
        var yearStart = new DateOnly(year, 1, 1);
        var unpaid = await db.Set<Absence>()
            .Where(a => a.EmployeeId == employeeId && a.Type == AbsenceType.UnpaidLeave &&
                        a.From <= monthEnd && a.To >= yearStart)
            .ToListAsync();
        var before = new HashSet<DateOnly>();
        var current = new HashSet<DateOnly>();
        foreach (var a in unpaid)
        {
            var from = a.From < yearStart ? yearStart : a.From;
            var to = a.To > monthEnd ? monthEnd : a.To;
            for (var day = from; day <= to; day = day.AddDays(1))
            {
                if (!WorkCalendar.IsWorkingDay(day)) continue;
                if (day < monthStart) before.Add(day);
                else current.Add(day);
            }
        }
        var counted = Math.Min(current.Count, Math.Max(0, 30 - before.Count));
        return (counted, current.Count - counted);
    }

    private async Task EnsureUnpaidLeaveHealthDataAsync(int companyId, int year, int month)
    {
        var start = new DateOnly(year, month, 1);
        var end = start.AddMonths(1).AddDays(-1);
        var hasUnpaid = await db.Set<Absence>().AnyAsync(a =>
            a.Employee!.CompanyId == companyId && a.Type == AbsenceType.UnpaidLeave &&
            a.From <= end && a.To >= start);
        if (hasUnpaid)
            throw new ValidationFailedException(new[]
            {
                "Декларация обр. 1/6 е блокирана: за неплатения отпуск липсват данни дали служителят е осигурен на друго основание и кой дължи здравната вноска. Не подавайте декларация с нулева или непроверена здравна вноска."
            });
    }

    public async Task<List<D1Row>> D1Async(int companyId, int year, int month)
    {
        await EnsureUnpaidLeaveHealthDataAsync(companyId, year, month);
        await EnsureSickLeaveEligibilityAsync(companyId, year, month);
        var run = await RunAsync(companyId, year, month) ?? throw new ValidationFailedException(new[] { "Няма изчислени заплати за месеца." });
        return run.Payslips.OrderBy(p => p.Employee!.LastName).Select(p =>
        {
            var e = p.Employee!;
            var insuredDays = p.DaysWorked + p.PaidLeaveDays;
            return new D1Row(e.Egn, e.FullName, InsuredType: 1, p.NkpdCode ?? e.NkpdCode, insuredDays, p.SickDaysEmployer + p.SickDaysNoi, p.UnpaidDays,
                p.MaternityDays, HoursWorked: p.DaysWorked * e.HoursPerDay, p.InsurableIncome,
                p.EePension + p.ErPension + p.EeSickness + p.ErSickness + p.EeUnemployment + p.ErUnemployment,
                p.EeHealth + p.ErHealth, p.EeUpf + p.ErUpf, p.ErAccident, p.ErGuarantee, p.Gross, p.TaxableIncome, p.IncomeTax, p.Net);
        }).ToList();
    }

    public async Task<List<D6Row>> D6Async(int companyId, int year, int month)
    {
        var rows = await D1Async(companyId, year, month);
        return new List<D6Row>
        {
            new("ДОО (без ТЗПБ)", rows.Sum(r => r.SocialSecurity)),
            new("ТЗПБ", rows.Sum(r => r.Accident)),
            new("ГВРС", rows.Sum(r => r.Guarantee)),
            new("Здравно осигуряване", rows.Sum(r => r.Health)),
            new("ДЗПО (УПФ)", rows.Sum(r => r.Upf)),
            new("Данък по чл. 42 ЗДДФЛ", rows.Sum(r => r.IncomeTax)),
        };
    }

    /// <summary>
    /// The Д1 file (EMPL2021.TXT) for a month. Absence mapping: maternity/child care days go to т. 16.3,
    /// unpaid leave to т. 16.5 (counted towards service, up to 30 days a year), the employer's first sick days to т. 16.А.
    /// </summary>
    public async Task<byte[]> D1FileAsync(int companyId, int year, int month)
    {
        var company = await db.Companies.SingleAsync(c => c.Id == companyId);
        await EnsureUnpaidLeaveHealthDataAsync(companyId, year, month);
        await EnsureSickLeaveEligibilityAsync(companyId, year, month);
        var run = await RunAsync(companyId, year, month) ?? throw new ValidationFailedException(new[] { "Няма изчислени заплати за месеца." });

        var monthStart = new DateOnly(year, month, 1);
        var monthEnd = monthStart.AddMonths(1).AddDays(-1);
        var errors = new List<string>();
        // The file is written from the codes and values stored with the payslips at calculation time, after checking
        // that they still match the company's current data; a payroll calculated before the official nomenclatures
        // were introduced must be recalculated.
        var (activity, activityError) = PayrollNormative.CheckActivity(company.ActivityCode, monthEnd);
        if (activityError is not null) errors.Add(activityError);
        var budget = company.MinimumIncomeRegimeOn(monthEnd) == MinimumIncomeRegime.BudgetEnterprise;
        // Наредба № Н-13, приложение № 1, т. 12.3: budget enterprises that do not apply the МОД write code 99.
        var mainActivityRow = budget ? "99" : company.MainActivityNumber;
        var modTable = NomenclatureCatalog.MinimumIncomeTableFor(monthEnd);
        if (modTable is null) errors.Add(NomenclatureCatalog.Missing("Приложение № 1 към ЗБДОО", monthEnd).Message);
        else if (activity is not null && !budget)
        {
            var rows = modTable.RowsForActivity(activity.Code, int.TryParse(company.MainActivityNumber, out var dr) ? dr : null);
            if (!int.TryParse(company.MainActivityNumber, out var declared) || rows.All(r => r.Row != declared))
                errors.Add($"Поредният номер на основната икономическа дейност „{company.MainActivityNumber}“ не е ред от {modTable.Info.Appendix} за КИД {activity.Code}. " +
                           $"Възможни редове: {string.Join(", ", rows.Select(r => r.Row))}.");
        }
        foreach (var p in run.Payslips)
        {
            if (p.QualificationGroup is null || p.NkpdCode is null || p.AccidentRate is null || p.ActivityCode is null)
                errors.Add($"{p.Employee!.FullName}: фишът е изчислен без проверени номенклатури; преизчислете заплатите за месеца.");
            else if (activity is not null && p.ActivityCode != activity.Code)
                errors.Add($"{p.Employee!.FullName}: фишът е изчислен с КИД {p.ActivityCode}, а фирмата вече е с КИД {activity.Code}; преизчислете заплатите.");
            else if (p.MinimumInsurableIncomeRow is { } row && row.ToString() != company.MainActivityNumber.Trim())
                errors.Add($"{p.Employee!.FullName}: фишът е изчислен по ред {row} от приложението, а поредният номер на основната дейност на фирмата вече е „{company.MainActivityNumber}“; преизчислете заплатите.");
        }
        // The nomenclatures and tables of the month must still be loaded and approved when the file is written.
        errors.AddRange(await new AccAI.Data.Regulatory.NomenclatureService(db).PayrollBlockersAsync(monthEnd));
        if (errors.Count > 0) throw new ValidationFailedException(errors);

        PayrollRates rates;
        try { rates = (await new AccAI.Data.Regulatory.RegulatoryRuleEngine(db).PayrollRatesForAsync(monthEnd)).Rates; }
        catch (RegulatoryDataMissingException ex) { throw new ValidationFailedException(new[] { ex.Message }); }
        var unpaidByEmployee = new Dictionary<int, (int Counted, int NotCounted)>();
        foreach (var p in run.Payslips)
            unpaidByEmployee[p.EmployeeId] = await UnpaidLeaveDaysForMonthAsync(p.EmployeeId, year, month);
        var records = run.Payslips.OrderBy(p => p.Employee!.LastName).Select(p =>
        {
            var e = p.Employee!;
            var old = BulgarianIds.BirthDateFromEgn(e.Egn) is { Year: < 1960 };
            var first = e.StartDate > monthStart ? e.StartDate.Day : 1;
            var last = e.EndDate is { } end && end < monthEnd ? end.Day : monthEnd.Day;
            var initials = string.Concat(new[] { e.FirstName, e.MiddleName }.Where(x => x.Length > 0).Select(x => x[0]));
            var unpaid = unpaidByEmployee[e.Id];
            return new D1Record(month, year, company.Eik, e.Egn, e.LastName, initials, InsuredType: 1,
                first, last,
                DaysWithContributions: p.DaysWorked + p.PaidLeaveDays, DaysSick: p.SickDaysNoi, DaysChildCare: p.MaternityDays,
                DaysWithoutContributions: unpaid.NotCounted, DaysUnpaidLeaveCounted: unpaid.Counted, DaysSickEmployer: p.SickDaysEmployer,
                StatutoryHours: 8, DailyHours: e.HoursPerDay,
                HoursWorked: (p.DaysWorked + p.PaidLeaveDays) * e.HoursPerDay, OvertimeHours: 0,
                QualificationGroup: p.QualificationGroup!.Value, NomenclatureCatalog.KidD1Code(p.ActivityCode!), mainActivityRow,
                p.InsurableIncome,
                ErDooPercent: (old ? rates.ErPensionOld : rates.ErPension) + rates.ErSickness + rates.ErUnemployment,
                EeDooPercent: (old ? rates.EePensionOld : rates.EePension) + rates.EeSickness + rates.EeUnemployment,
                rates.ErHealth, rates.EeHealth, p.AccidentRate!.Value,
                ErUpfPercent: old ? 0 : rates.ErUpf, EeUpfPercent: old ? 0 : rates.EeUpf,
                p.Gross, rates.ErGuarantee, p.TaxableIncome, p.IncomeTax, p.Net);
        });
        try { return NapPayrollFiles.D1(records.ToList()); }
        catch (InvalidDataException ex) { throw new ValidationFailedException(new[] { ex.Message }); }
    }

    /// <summary>The Д6 file (NRA62007.TXT): one block for contributions (вид плащане 5) and one for the tax (8).</summary>
    public async Task<byte[]> D6FileAsync(int companyId, int year, int month)
    {
        var company = await db.Companies.SingleAsync(c => c.Id == companyId);
        var rows = await D1Async(companyId, year, month);
        var date = new DateOnly(year, month, 1).AddMonths(1).AddDays(-1);
        var blocks = new List<D6Block>
        {
            new(month, year, date, PaymentType: 5,
                Doo: rows.Sum(r => r.SocialSecurity + r.Accident), TeachersFund: 0, Upf: rows.Sum(r => r.Upf), Ppf: 0,
                Health: rows.Sum(r => r.Health), Guarantee: rows.Sum(r => r.Guarantee), Tax: 0, AdvanceTax: 0),
        };
        var tax = rows.Sum(r => r.IncomeTax);
        if (tax > 0) blocks.Add(new D6Block(month, year, date, PaymentType: 8, 0, 0, 0, 0, 0, 0, tax, 0));
        return NapPayrollFiles.D6(new D6Header(company.Eik, company.Name, null, null), blocks);
    }

    private async Task<Dictionary<string, int>> EnsureAccountsAsync(int companyId) =>
        (await new AccountService(db).EnsureTemplateAccountsAsync(companyId)).ToDictionary(kv => kv.Key, kv => kv.Value.Id);
}
