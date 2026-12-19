using AccAI.Core.Entities;

namespace AccAI.Core.Nomenclatures;

/// <summary>Where one normative table comes from: act, article, appendix, period, currency and version.</summary>
public sealed record NormativeTableInfo(
    string Law,
    string Gazette,
    string Article,
    string Appendix,
    DateOnly ValidFrom,
    DateOnly ValidTo,
    string Unit,
    string NormativeVersion,
    string SourceUrl,
    string OriginalSha256)
{
    public bool Covers(DateOnly date) => ValidFrom <= date && date <= ValidTo;
    public string Period => $"{ValidFrom:dd.MM.yyyy} – {ValidTo:dd.MM.yyyy}";
    public string Citation => $"{Law}, {Article}, {Appendix} ({Gazette}), период {Period}";
}

/// <summary>
/// One part of the КИД column of a row: a КИД prefix, the prefixes it excludes ("без ..."), and the condition stated in
/// the row's name. Conditions on personnel (e.g. only nurses) belong to the employee; conditions on the activity
/// (railway transport, brokers of electricity or gas, Централен кооперативен съюз) are met only when the accountant
/// declared that row as the company's main activity row.
/// </summary>
public sealed record MinimumIncomeSelector(string Include, IReadOnlyList<string> Exclude, string? Requires, IReadOnlyList<string> Forbids)
{
    public bool MatchesActivity(string kidClass) =>
        Include.Length > 0 && kidClass.StartsWith(Include, StringComparison.Ordinal) &&
        !Exclude.Any(x => kidClass.StartsWith(x, StringComparison.Ordinal));
}

/// <summary>A row of Appendix 1/1A: КИД text and name as in the Gazette, and the amounts for groups 1–9 (null = blank cell).</summary>
public sealed record MinimumIncomeRow(int Row, string Sections, string KidText, string Name, IReadOnlyList<MinimumIncomeSelector> Selectors, IReadOnlyList<decimal?> Amounts);

/// <summary>Condition keys used in the rows' selectors.</summary>
public static class MinimumIncomeConditions
{
    public const string HealthStaff = "HEALTH_STAFF";
    public const string HospitalHead = "HOSPITAL_HEAD";
    public const string ProFootballer = "PRO_FOOTBALLER";
    public const string Railway = "RAILWAY";
    public const string ElectricityBroker = "ELECTRICITY_BROKER";
    public const string GasBroker = "GAS_BROKER";
    public const string CentralCooperativeUnion = "CENTRAL_COOP_UNION";

    public static readonly IReadOnlySet<string> Personnel = new HashSet<string> { HealthStaff, HospitalHead, ProFootballer };

    public static string? KeyOf(MinimumIncomePersonnel p) => p switch
    {
        MinimumIncomePersonnel.HealthCareStaff => HealthStaff,
        MinimumIncomePersonnel.HospitalHeadOfClinic => HospitalHead,
        MinimumIncomePersonnel.ProfessionalFootballer => ProFootballer,
        _ => null,
    };
}

public enum MinimumIncomeFailure
{
    None,
    NoRowForActivity,
    MainActivityRowNotForActivity,
    ConditionNotDeclared,
    AmbiguousRow,
    BlankCell,
    InvalidGroup,
}

/// <summary>The outcome of looking up the minimum insurable income. Never a default value: either a row and amount, or why not.</summary>
public sealed record MinimumIncomeResolution(
    MinimumIncomeFailure Failure, decimal? Amount, MinimumIncomeRow? Row, IReadOnlyList<MinimumIncomeRow> Candidates, string? Error)
{
    public bool Success => Failure == MinimumIncomeFailure.None;
}

/// <summary>Appendix 1 or 1A: minimum insurable income by main economic activity and qualification group.</summary>
public sealed class MinimumIncomeTable(NormativeTableInfo info, IReadOnlyList<string> groups, IReadOnlyList<MinimumIncomeRow> rows)
{
    public NormativeTableInfo Info { get; } = info;
    /// <summary>Column headings 1–9 (the classes of НКПД).</summary>
    public IReadOnlyList<string> Groups { get; } = groups;
    public IReadOnlyList<MinimumIncomeRow> Rows { get; } = rows;

    /// <summary>
    /// Rows whose КИД column covers the activity, whatever their conditions: the possible values of the company's
    /// "пореден номер на основната икономическа дейност". A row with no КИД (Централен кооперативен съюз) is included
    /// only when it is the declared row.
    /// </summary>
    public IReadOnlyList<MinimumIncomeRow> RowsForActivity(string kidClass, int? declaredRow = null) =>
        Rows.Where(r => r.Selectors.Any(s => s.MatchesActivity(kidClass)) ||
                        (declaredRow == r.Row && r.Selectors.Any(s => s.Include.Length == 0))).ToList();

    public MinimumIncomeResolution Resolve(string kidClass, int group, MinimumIncomePersonnel personnel, int? declaredRow)
    {
        MinimumIncomeResolution Fail(MinimumIncomeFailure f, string message, IReadOnlyList<MinimumIncomeRow>? candidates = null, MinimumIncomeRow? row = null) =>
            new(f, null, row, candidates ?? [], message + $" ({Info.Citation})");

        if (group is < 1 or > 9)
            return Fail(MinimumIncomeFailure.InvalidGroup, $"Квалификационна група {group} няма колона в таблицата на минималните осигурителни доходи.");
        var byActivity = RowsForActivity(kidClass, declaredRow);
        if (byActivity.Count == 0)
            return Fail(MinimumIncomeFailure.NoRowForActivity, $"Няма ред за КИД {kidClass}.");
        if (declaredRow is { } d && byActivity.All(r => r.Row != d))
            return Fail(MinimumIncomeFailure.MainActivityRowNotForActivity,
                $"Посоченият пореден номер на основната икономическа дейност {d} не е ред за КИД {kidClass}. Възможни редове: {string.Join(", ", byActivity.Select(r => r.Row))}.", byActivity);

        var personnelKey = MinimumIncomeConditions.KeyOf(personnel);
        var declared = declaredRow is { } dr ? Rows.FirstOrDefault(r => r.Row == dr) : null;
        bool Met(MinimumIncomeSelector s, MinimumIncomeRow row)
        {
            if (s.Include.Length == 0 ? declaredRow != row.Row : !s.MatchesActivity(kidClass)) return false;
            if (s.Requires is { } req)
            {
                var ok = MinimumIncomeConditions.Personnel.Contains(req) ? personnelKey == req : declaredRow == row.Row;
                if (!ok) return false;
            }
            foreach (var f in s.Forbids)
            {
                if (MinimumIncomeConditions.Personnel.Contains(f)) { if (personnelKey == f) return false; }
                else if (declared is not null && declared.Selectors.Any(x => x.Requires == f && x.MatchesActivity(kidClass))) return false;
            }
            return true;
        }

        var applicable = byActivity.Where(r => r.Selectors.Any(s => Met(s, r))).ToList();
        if (applicable.Count == 0)
            return Fail(MinimumIncomeFailure.ConditionNotDeclared,
                $"Редовете за КИД {kidClass} се прилагат само при условие, посочено в наименованието им: " +
                string.Join("; ", byActivity.Select(r => $"ред {r.Row} „{r.Name}“")) +
                ". Посочете категорията персонал на служителя или поредния номер на основната дейност на фирмата.", byActivity);

        MinimumIncomeRow chosen;
        if (declaredRow is { } dd && applicable.FirstOrDefault(r => r.Row == dd) is { } match) chosen = match;
        else if (applicable.Count == 1) chosen = applicable[0];
        else if (applicable.Select(r => r.Amounts[group - 1]).Distinct().Count() == 1) chosen = applicable[0];
        else
            return Fail(MinimumIncomeFailure.AmbiguousRow,
                $"За КИД {kidClass} има няколко реда с различни суми ({string.Join(", ", applicable.Select(r => r.Row))}). " +
                "Посочете поредния номер на основната икономическа дейност в „Данни за фирмата“.", applicable);

        if (chosen.Amounts[group - 1] is not { } amount)
            return Fail(MinimumIncomeFailure.BlankCell,
                $"В ред {chosen.Row} „{chosen.Name}“ няма стойност за квалификационна група {group} ({Groups[group - 1]}).", applicable, chosen);
        return new MinimumIncomeResolution(MinimumIncomeFailure.None, amount, chosen, applicable, null);
    }
}

/// <summary>A row of Appendix 2/2A: ТЗПБ contribution by КИД division.</summary>
public sealed record AccidentRateRow(int Row, string Code, string Name, decimal Rate);

public sealed record AccidentRateResolution(bool Success, decimal? Rate, AccidentRateRow? Row, string? Error);

/// <summary>Appendix 2 or 2A: contributions to the fund „Трудова злополука и професионална болест“ by КИД division.</summary>
public sealed class AccidentRateTable(NormativeTableInfo info, IReadOnlyList<AccidentRateRow> rows)
{
    public NormativeTableInfo Info { get; } = info;
    public IReadOnlyList<AccidentRateRow> Rows { get; } = rows;
    public IReadOnlySet<decimal> Rates { get; } = rows.Select(r => r.Rate).ToHashSet();

    public AccidentRateResolution Resolve(string kidClass)
    {
        var division = kidClass.Length >= 2 ? kidClass[..2] : kidClass;
        var row = Rows.FirstOrDefault(r => r.Code == division);
        return row is null
            ? new(false, null, null, $"Няма ред за раздел {division} по КИД-2025 ({Info.Citation}).")
            : new(true, row.Rate, row, null);
    }
}
