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
    IReadOnlyList<string> Warnings);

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

        // Minimum insurable income.
        decimal? mod = null; int? modRow = null; var modManual = false; var modSource = "";
        var table = NomenclatureCatalog.MinimumIncomeTableFor(date);
        MinimumIncomeResolution? res = table?.Resolve(kidClass, group!.Value, employee.MinimumIncomePersonnel, declaredRow);
        if (res is { Success: true })
        {
            mod = res.Amount; modRow = res.Row!.Row;
            modSource = $"{table!.Info.Citation}, ред {res.Row.Row} („{res.Row.KidText}“ {res.Row.Name}), група {group} ({table.Groups[group!.Value - 1]})";
            if (employee.MinimumInsurableIncomeOverride is not null)
                warnings.Add($"{who}: въведеният ръчно МОД не се използва, защото има официална стойност по {table.Info.Appendix}, ред {res.Row.Row}.");
        }
        else if (res is { Failure: MinimumIncomeFailure.MainActivityRowNotForActivity })
        {
            errors.Add(res.Error!);
        }
        else if (employee.HasCompleteManualMinimumInsurableIncome)
        {
            var manualKid = NomenclatureCatalog.KidClassCode(employee.MinimumInsurableIncomeActivityCode);
            if (manualKid != kidClass)
                errors.Add($"{who}: ръчният МОД е посочен за КИД {manualKid}, а основната дейност на фирмата е {kidClass}.");
            else if (employee.MinimumInsurableIncomeGroup != group)
                errors.Add($"{who}: ръчният МОД е посочен за квалификационна група {employee.MinimumInsurableIncomeGroup}, а длъжността по НКПД е от група {group}.");
            else
            {
                MinimumWage? wage = null;
                try { wage = MinimumWage.For(date); } catch (RegulatoryDataMissingException ex) { errors.Add(ex.Message); }
                if (wage is not null && employee.MinimumInsurableIncomeOverride < wage.Monthly)
                    errors.Add($"{who}: ръчният МОД {employee.MinimumInsurableIncomeOverride:0.00} е под минималната работна заплата {wage.Monthly:0.00} за {date:MM.yyyy} г.");
                else if (wage is not null)
                {
                    mod = employee.MinimumInsurableIncomeOverride; modManual = true;
                    modSource = $"РЪЧНО ВЪВЕДЕН: {employee.MinimumInsurableIncomeLaw}, {employee.MinimumInsurableIncomeAppendix}, ред {employee.MinimumInsurableIncomeRow}, " +
                                $"КИД {manualKid}, група {employee.MinimumInsurableIncomeGroup}" +
                                (employee.MinimumInsurableIncomeEnteredBy is { } by ? $"; въведен от {by}" : "") +
                                (string.IsNullOrWhiteSpace(employee.MinimumInsurableIncomeSource) ? "" : "; " + employee.MinimumInsurableIncomeSource);
                    warnings.Add($"{who}: използва се ръчно въведен минимален осигурителен доход {mod:0.00} евро – " +
                                 (res?.Error ?? $"няма обнародвана и импортирана таблица за {date:MM.yyyy} г."));
                }
            }
        }
        else
        {
            errors.Add($"{who}: " + (res?.Error ?? $"няма обнародвана и импортирана таблица на минималните осигурителни доходи за {date:MM.yyyy} г.") +
                       " Без проверена стойност изчислението не продължава; ръчен МОД се допуска само с посочени закон, приложение, ред, КИД и група.");
        }

        // ТЗПБ.
        decimal? rate = null; int? rateRow = null; var rateManual = false; var rateSource = "";
        var rateTable = NomenclatureCatalog.AccidentRateTableFor(date);
        if (company.AccidentRateIsManual)
        {
            if (string.IsNullOrWhiteSpace(company.AccidentRateManualReason) || string.IsNullOrWhiteSpace(company.AccidentRateManualBasis))
                errors.Add("Ръчната ставка за ТЗПБ е без основание и обяснение.");
            else if (rateTable is not null && !rateTable.Rates.Contains(company.AccidentRate))
                errors.Add($"Ръчната ставка за ТЗПБ {company.AccidentRate:0.0#}% не е ставка от {rateTable.Info.Appendix} ({string.Join(", ", rateTable.Rates.Order().Select(r => r.ToString("0.0#")))}%).");
            else if (rateTable is null)
                errors.Add($"Няма обнародвана и импортирана таблица на вноските за ТЗПБ за {date:MM.yyyy} г.; ръчна ставка не може да се провери.");
            else
            {
                rate = company.AccidentRate; rateManual = true;
                rateSource = $"РЪЧНО ИЗКЛЮЧЕНИЕ: {company.AccidentRateManualBasis}; причина: {company.AccidentRateManualReason}" +
                             (company.AccidentRateManualBy is { } by ? $"; въведено от {by}" : "");
                var official = rateTable.Resolve(kidClass);
                warnings.Add($"Ставката за ТЗПБ {rate:0.0#}% е въведена ръчно" + (official.Success ? $" (по {rateTable.Info.Appendix} за раздел {official.Row!.Code} ставката е {official.Rate:0.0#}%)." : "."));
            }
        }
        else if (rateTable is null)
            errors.Add($"Няма обнародвана и импортирана таблица на диференцираните вноски за ТЗПБ за {date:MM.yyyy} г.");
        else
        {
            var r = rateTable.Resolve(kidClass);
            if (!r.Success) errors.Add(r.Error!);
            else
            {
                rate = r.Rate; rateRow = r.Row!.Row;
                rateSource = $"{rateTable.Info.Citation}, КИД {r.Row.Code} „{r.Row.Name}“ – {r.Rate:0.0#}%";
            }
        }

        if (errors.Count > 0 || mod is null || rate is null) return (null, errors);
        return (new PayrollNormativeBasis(date, activity, occupation!, group!.Value, mod.Value, modRow, modManual, modSource,
            rate.Value, rateRow, rateManual, rateSource, NomenclatureCatalog.KidFor(date)!.Manifest.Version,
            NomenclatureCatalog.NkpdFor(date)!.Manifest.Version, warnings), errors);
    }
}
