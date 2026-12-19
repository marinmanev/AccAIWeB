using AccAI.Core.Entities;
using AccAI.Core.Nomenclatures;

namespace AccAI.Core.Payroll;

/// <summary>
/// Checks a minimum insurable income (МОД) typed on the employee card. КСО, чл. 6, ал. 2, т. 3 and ал. 3 leave the МОД to
/// the State Social Security Budget Act alone, so a typed value is lawful only as a transcription of a cell of the
/// official appendix for the period: same act, appendix, row, КИД, qualification group and amount. Anything else (a
/// row that does not exist, a row of another activity, another group, a different amount, a period without a published
/// table, an empty basis) is refused. The calculation itself never uses the typed value (see PayrollNormative).
/// </summary>
public static class ManualMinimumIncome
{
    private static string Norm(string? s) => string.Join(' ', (s ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();

    /// <param name="companyActivity">The company's КИД class (any form: "6920" or "69.20").</param>
    /// <param name="group">The employee's qualification group from НКПД, when known.</param>
    public static List<string> Validate(Employee e, string? companyActivity, int? group, DateOnly date)
    {
        var errors = new List<string>();
        if (e.MinimumInsurableIncomeOverride is not { } amount) return errors;
        if (amount <= 0) errors.Add("Ръчен МОД: стойността трябва да е положителна.");
        if (string.IsNullOrWhiteSpace(e.MinimumInsurableIncomeLaw)) errors.Add("Ръчен МОД: липсва нормативното основание (закон).");
        if (string.IsNullOrWhiteSpace(e.MinimumInsurableIncomeAppendix)) errors.Add("Ръчен МОД: липсва приложението.");
        if (e.MinimumInsurableIncomeRow is not > 0) errors.Add("Ръчен МОД: липсва номерът на реда.");
        if (e.MinimumInsurableIncomeGroup is not (>= 1 and <= 9)) errors.Add("Ръчен МОД: квалификационната група е от 1 до 9.");
        if (string.IsNullOrWhiteSpace(e.MinimumInsurableIncomeActivityCode)) errors.Add("Ръчен МОД: липсва кодът по КИД.");
        if (errors.Count > 0) return errors;

        MinimumIncomeTable? table;
        try { table = NomenclatureCatalog.MinimumIncomeTableFor(date); }
        catch (RegulatoryDataMissingException ex) { errors.Add("Ръчен МОД: " + ex.Message); return errors; }
        if (table is null)
        {
            errors.Add($"Ръчен МОД: за {date:dd.MM.yyyy} г. няма обнародвана и импортирана таблица на минималните осигурителни доходи. " +
                       "Ръчна стойност не замества липсващ справочник.");
            return errors;
        }
        if (Norm(e.MinimumInsurableIncomeLaw) != Norm(table.Info.Law))
            errors.Add($"Ръчен МОД: основанието „{e.MinimumInsurableIncomeLaw}“ не е актът в сила към {date:dd.MM.yyyy} г. ({table.Info.Law}, {table.Info.Gazette}).");
        if (Norm(e.MinimumInsurableIncomeAppendix) != Norm(table.Info.Appendix))
            errors.Add($"Ръчен МОД: за {date:dd.MM.yyyy} г. се прилага {table.Info.Appendix} ({table.Info.Period}), не „{e.MinimumInsurableIncomeAppendix}“.");
        var row = table.Rows.FirstOrDefault(r => r.Row == e.MinimumInsurableIncomeRow);
        if (row is null)
        {
            errors.Add($"Ръчен МОД: в {table.Info.Appendix} няма ред {e.MinimumInsurableIncomeRow} (редовете са от {table.Rows.Min(r => r.Row)} до {table.Rows.Max(r => r.Row)}).");
            return errors;
        }
        var manualKid = NomenclatureCatalog.KidClassCode(e.MinimumInsurableIncomeActivityCode);
        var companyKid = NomenclatureCatalog.KidClassCode(companyActivity);
        if (companyKid.Length > 0 && manualKid != companyKid)
            errors.Add($"Ръчен МОД: посочен е КИД {manualKid}, а основната дейност на фирмата е {companyKid}.");
        if (!row.Selectors.Any(s => s.MatchesActivity(manualKid)))
            errors.Add($"Ръчен МОД: ред {row.Row} („{row.KidText}“ {row.Name}) не обхваща КИД {manualKid}.");
        if (group is { } g && e.MinimumInsurableIncomeGroup != g)
            errors.Add($"Ръчен МОД: посочена е квалификационна група {e.MinimumInsurableIncomeGroup}, а длъжността по НКПД е от група {g}.");
        if (errors.Count > 0) return errors;
        var cell = row.Amounts[e.MinimumInsurableIncomeGroup!.Value - 1];
        if (cell is null)
            errors.Add($"Ръчен МОД: в ред {row.Row} няма стойност за група {e.MinimumInsurableIncomeGroup}. Ръчна стойност не попълва празна клетка на закона.");
        else if (cell != amount)
            errors.Add($"Ръчен МОД: {amount:0.00} не съвпада със стойността {cell:0.00} по {table.Info.Appendix}, ред {row.Row}, група {e.MinimumInsurableIncomeGroup}. " +
                       "Минималният осигурителен доход се определя само от закона (чл. 6, ал. 2, т. 3 КСО).");
        return errors;
    }
}
