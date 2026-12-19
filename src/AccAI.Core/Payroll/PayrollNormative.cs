using AccAI.Core.Entities;
using AccAI.Core.Nomenclatures;

namespace AccAI.Core.Payroll;

/// <summary>
/// The codes and normative values behind one employee's payslip: the company's КИД class, the employee's НКПД
/// occupation and qualification group, the minimum insurable income (МОД) and the ТЗПБ rate, each with its source.
/// </summary>
public sealed record PayrollNormativeBasis(
    DateOnly Date,
    ClassificationItem Activity,
    ClassificationItem Occupation,
    int QualificationGroup,
    decimal MinimumInsurableIncome,
    int? MinimumInsurableIncomeRow,
    bool MinimumInsurableIncomeManual,
    string MinimumInsurableIncomeSource,
    decimal AccidentRate,
    int? AccidentRateRow,
    bool AccidentRateManual,
    string AccidentRateSource,
    string KidVersion,
    string NkpdVersion,
    IReadOnlyList<string> Warnings,
    MinimumIncomeRule MinimumIncomeRule = MinimumIncomeRule.Table);

/// <summary>Where the floor of the insurable income comes from.</summary>
public enum MinimumIncomeRule
{
    /// <summary>The МОД of the appendix (КСО, чл. 6, ал. 3, first case); for a specialised enterprise 50% of it (note 2).</summary>
    Table,
    /// <summary>
    /// The appendix determines no МОД for the activity and group (its cell is blank), so the floor is the minimum monthly
    /// wage (КСО, чл. 6, ал. 3: "за лицата, за които не е определен минимален осигурителен доход – минималната месечна
    /// работна заплата"). Whether this floor is prorated for part-time work or an incomplete month is not stated; the
    /// payroll stops when that question changes the result.
    /// </summary>
    MinimumWageNoMod,
    /// <summary>
    /// Budget enterprise (note 4): the МОД is not applied. The floor (none, or the minimum wage) is unresolved; the
    /// amount is 0 and the payroll stops whenever the gross pay is below the minimum wage, the only case where the two
    /// readings differ.
    /// </summary>
    BudgetEnterprise,
}

/// <summary>
/// Determines the normative basis of a payslip from the official nomenclatures and tables. Every code must exist in
/// the classification in force on the date, and every value must come from a row of the official table or from an
/// explicit manual entry with its legal basis. There is no default value for an unknown code or a missing row: the
/// calculation stops with the reason.
/// </summary>
public static class PayrollNormative
{
    public static PayrollNormativeBasis Resolve(Company company, Employee employee, DateOnly date)
    {
        var (basis, errors) = TryResolve(company, employee, date);
        if (basis is null) throw new RegulatoryDataMissingException(string.Join(" ", errors));
        return basis;
    }

    /// <summary>The КИД class of the company checked against КИД-2025 for the date.</summary>
    public static (ClassificationItem? Item, string? Error) CheckActivity(string? activityCode, DateOnly date)
    {
        if (NomenclatureCatalog.KidFor(date) is not { } kid) return (null, NomenclatureCatalog.Missing("КИД-2025", date).Message);
        var code = NomenclatureCatalog.KidClassCode(activityCode);
        if (code.Length == 0) return (null, "Фирмата няма код на основната икономическа дейност по КИД-2025 („Данни за фирмата“).");
        var check = kid.Check(code, date);
        return check.IsValid ? (check.Item, null) : (null, "КИД на фирмата: " + check.Error);
    }

    /// <summary>The НКПД occupation of the employee checked against НКПД-2011 for the date, with its qualification group.</summary>
    public static (ClassificationItem? Item, int? Group, string? Error) CheckOccupation(string? nkpdCode, DateOnly date)
    {
        if (NomenclatureCatalog.NkpdFor(date) is not { } nkpd) return (null, null, NomenclatureCatalog.Missing("НКПД-2011", date).Message);
        var code = (nkpdCode ?? "").Trim();
        if (code.Length == 0) return (null, null, "Липсва код по НКПД.");
        var check = nkpd.Check(code, date);
        if (!check.IsValid) return (null, null, "НКПД: " + check.Error);
        var (group, error) = NomenclatureCatalog.QualificationGroup(nkpd, check.Item!);
        return group is null ? (null, null, error) : (check.Item, group, null);
    }

    public static (PayrollNormativeBasis? Basis, List<string> Errors) TryResolve(Company company, Employee employee, DateOnly date)
    {
        var errors = new List<string>();
        var warnings = new List<string>();
        var who = employee.FullName;

        var (activity, activityError) = CheckActivity(company.ActivityCode, date);
        if (activityError is not null) errors.Add(activityError);
        var (occupation, group, occupationError) = CheckOccupation(employee.NkpdCode, date);
        if (occupationError is not null) errors.Add($"{who}: {occupationError}");
        if (errors.Count > 0) return (null, errors);

        var kidClass = activity!.Code;
        int? declaredRow = int.TryParse(company.MainActivityNumber, out var n) ? n : null;

        // Minimum insurable income. The value comes only from the official appendix for the period (ЗБДОО, чл. 9, and
        // КСО, чл. 6, ал. 2, т. 3 and ал. 3). A value typed by the accountant never replaces or fills in the table: no
        // provision of КСО or ЗБДОО lets the insurer set its own МОД, so every failure of the table stops the calculation
        // with its own reason (see docs/PAYROLL_NORMATIVE_AUDIT_2026.md, section 3).
        decimal? mod = null; int? modRow = null; var modSource = "";
        var table = NomenclatureCatalog.MinimumIncomeTableFor(date);
        var regime = company.MinimumIncomeRegimeOn(date);
        var rule = MinimumIncomeRule.Table;
        if (regime == MinimumIncomeRegime.BudgetEnterprise)
        {
            mod = 0m; rule = MinimumIncomeRule.BudgetEnterprise;
            modSource = $"МОД не се прилага – бюджетно предприятие (бележка 4 към приложения № 1/1А на ЗБДОО; {company.MinimumIncomeRegimeEvidence}). " +
                        "Д1, т. 12.3 = 99 (Наредба № Н-13).";
            warnings.Add(BudgetEnterpriseUnresolved(date));
        }
        else if (table is null)
        {
            errors.Add($"{who}: няма обнародвана и импортирана таблица на минималните осигурителни доходи за {date:MM.yyyy} г. " +
                       "Без официалната таблица изчислението не продължава; ръчно въведен МОД не замества липсващ справочник.");
        }
        else
        {
            var res = table.Resolve(kidClass, group!.Value, employee.MinimumIncomePersonnel, declaredRow);
            if (res.Success)
            {
                mod = res.Amount; modRow = res.Row!.Row;
                modSource = $"{table.Info.Citation}, ред {res.Row.Row} („{res.Row.KidText}“ {res.Row.Name}), група {group} ({table.Groups[group!.Value - 1]})";
                if (regime == MinimumIncomeRegime.SpecializedDisabilityEnterprise)
                {
                    // Note 2 to Appendices 1/1A: 50 per cent of the МОД of the activity and group, for every employee of a
                    // specialised enterprise or cooperative of people with disabilities under the Persons with Disabilities Act.
                    mod = res.Amount!.Value * 0.5m;
                    modSource += $"; 50 на сто по бележка 2 към {table.Info.Appendix} (специализирано предприятие/кооперация по ЗХУ: {company.MinimumIncomeRegimeEvidence})";
                }
                if (employee.MinimumInsurableIncomeOverride is { } manual && manual != res.Amount)
                    warnings.Add($"{who}: въведеният ръчно МОД {manual:0.00} не се използва; прилага се официалната стойност {res.Amount:0.00} по {table.Info.Appendix}, ред {res.Row.Row}.");
            }
            else if (res.Failure == MinimumIncomeFailure.BlankCell && regime == MinimumIncomeRegime.Standard)
            {
                // The appendix sets no МОД for this activity and group: КСО, чл. 6, ал. 3 names the minimum wage as the floor.
                MinimumWage? wage = null;
                try { wage = MinimumWage.For(date); } catch (RegulatoryDataMissingException ex) { errors.Add(ex.Message); }
                if (wage is not null)
                {
                    mod = wage.Monthly; modRow = res.Row!.Row; rule = MinimumIncomeRule.MinimumWageNoMod;
                    modSource = $"{table.Info.Citation}, ред {res.Row.Row} („{res.Row.KidText}“ {res.Row.Name}) няма МОД за група {group}; " +
                                $"долна граница – минималната месечна работна заплата {wage.Monthly:0.00} € (чл. 6, ал. 3 КСО; {wage.Source})";
                    warnings.Add($"{who}: {table.Info.Appendix}, ред {res.Row.Row} не определя МОД за група {group}; осигурява се върху поне МРЗ {wage.Monthly:0.00} € (чл. 6, ал. 3 КСО).");
                }
            }
            else
            {
                errors.Add($"{who}: {FailureTitle(res.Failure)} {res.Error}" +
                           (res.Failure == MinimumIncomeFailure.BlankCell ? " За специализирано предприятие 50% от неопределен МОД не може да се изчисли." : "") +
                           (employee.MinimumInsurableIncomeOverride is not null ? " Въведеният ръчно МОД не замества официалната таблица." : ""));
            }
        }

        // ТЗПБ. КСО, чл. 6, ал. 1, т. 7 and ЗБДОО 2026, чл. 14: the rate is set by the act for groups of main economic
        // activities, nothing else. The rate of the company's КИД division for the period is the only lawful rate; a
        // "manual" rate is accepted only when it is that rate (it is then just a recorded confirmation). A different main
        // activity is expressed by changing the company's КИД, never by typing another division's rate.
        decimal? rate = null; int? rateRow = null; var rateSource = "";
        var rateTable = NomenclatureCatalog.AccidentRateTableFor(date);
        if (rateTable is null)
            errors.Add($"Няма обнародвана и импортирана таблица на диференцираните вноски за ТЗПБ за {date:MM.yyyy} г. Ставка от друг период не се използва.");
        else
        {
            var r = rateTable.Resolve(kidClass);
            if (!r.Success) errors.Add(r.Error!);
            else if (company.AccidentRateIsManual && company.AccidentRate != r.Rate)
                errors.Add(AccidentRateMismatch(company.AccidentRate, r, rateTable));
            else
            {
                rate = r.Rate; rateRow = r.Row!.Row;
                rateSource = $"{rateTable.Info.Citation}, КИД {r.Row.Code} „{r.Row.Name}“ – {r.Rate:0.0#}%";
                if (company.AccidentRateIsManual)
                    warnings.Add($"Отбелязаното ръчно изключение за ТЗПБ съвпада с официалната ставка {r.Rate:0.0#}% за раздел {r.Row.Code} и не променя изчислението.");
            }
        }

        if (errors.Count > 0 || mod is null || rate is null) return (null, errors);
        return (new PayrollNormativeBasis(date, activity, occupation!, group!.Value, mod.Value, modRow, false, modSource,
            rate.Value, rateRow, false, rateSource, NomenclatureCatalog.KidFor(date)!.Manifest.Version,
            NomenclatureCatalog.NkpdFor(date)!.Manifest.Version, warnings, rule), errors);
    }

    /// <summary>A short name of the kind of failure, so that the accountant sees which of the distinct cases occurred.</summary>
    public static string FailureTitle(MinimumIncomeFailure f) => f switch
    {
        MinimumIncomeFailure.NoRowForActivity => "Няма ред за дейността в таблицата на МОД.",
        MinimumIncomeFailure.MainActivityRowNotForActivity => "Посоченият ред не съответства на КИД.",
        MinimumIncomeFailure.ConditionNotDeclared => "Редът има специално условие, което не е декларирано.",
        MinimumIncomeFailure.AmbiguousRow => "Има няколко възможни реда.",
        MinimumIncomeFailure.BlankCell => "В реда няма стойност за квалификационната група.",
        MinimumIncomeFailure.InvalidGroup => "Невалидна квалификационна група.",
        _ => "",
    };

    /// <summary>
    /// Note 4 to Appendices 1/1A says the МОД does not apply to budget enterprises (§ 1, т. 1 ДР ЗСч). Which floor then
    /// applies is not settled: КСО, чл. 6, ал. 3 names the minimum wage "for persons for whom no МОД is determined",
    /// while note 4 says the МОД "is not applied". Until the interpretation is confirmed AccAI does not pick one.
    /// </summary>
    public static string BudgetEnterpriseUnresolved(DateOnly date) =>
        $"Бюджетно предприятие (бележка 4 към приложения № 1/1А на ЗБДОО): за {date:MM.yyyy} г. МОД не се прилага. Не е установено " +
        "по първичен източник дали минималната работна заплата е долна граница на осигурителния доход (чл. 6, ал. 3 КСО). " +
        "Ако брутното възнаграждение е под МРЗ, изчислението спира до правно потвърждение (docs/PAYROLL_NORMATIVE_AUDIT_2026.md, раздел 10).";

    public static string AccidentRateMismatch(decimal manual, AccidentRateResolution official, AccidentRateTable table) =>
        $"Ръчната ставка за ТЗПБ {manual:0.0#}% се различава от ставката {official.Rate:0.0#}% за раздел {official.Row!.Code} " +
        $"„{official.Row.Name}“ по {table.Info.Appendix} ({table.Info.Period}). Според чл. 6, ал. 1, т. 7 КСО и чл. 14 ЗБДОО ставката " +
        "зависи само от основната икономическа дейност; ако основната дейност е друга, променете КИД на фирмата.";
}
