namespace AccAI.Core.Archiving;

public sealed record RetentionNote(string Category, NormativeRule Rule, int Years, int? LastYear, DateOnly? KeepUntil);

/// <summary>
/// Minimum retention periods for accounting information. Deleting data from the web server does
/// not end the duty to keep it: the downloaded archive must be kept at least until these dates.
/// </summary>
public static class RetentionRules
{
    private const string Source =
        "Закон за счетоводството (ДВ бр. 95/2015, в сила от 01.01.2016); сроковете 50 и 10 години са потвърдени по вторични източници " +
        "(kik-info.com „Наръчник по ДОПК“, фиш I.V.4; trudipravo.bg); официалният текст не е прочетен";

    private const string StartQuestion =
        "Номерът на алинеята/точката и началото на срока (от началото на отчетния период, следващ този, за който се отнася информацията) " +
        "не са сверени с официалния текст; датата „съхранявай до“ е изчислена по това правило.";

    public static readonly NormativeRule Payroll = new(
        "Ведомости за заплати", null, "чл. 12, ал. 1, т. 1 ЗСч", Source,
        new DateOnly(2016, 1, 1), null, new DateOnly(2026, 12, 18), NormativeConfirmation.SecondarySources, StartQuestion);

    public static readonly NormativeRule RegistersAndStatements = new(
        "Счетоводни регистри и финансови отчети", null, "чл. 12, ал. 1, т. 2 ЗСч", Source,
        new DateOnly(2016, 1, 1), null, new DateOnly(2026, 12, 18), NormativeConfirmation.SecondarySources, StartQuestion);

    public const int PayrollYears = 50;
    public const int RegistersYears = 10;

    /// <summary>
    /// Keep-until date for information of <paramref name="lastYear"/>: the period starts on 1 January of the
    /// following year and lasts <paramref name="years"/> years, so it ends on 31 December of lastYear + years.
    /// </summary>
    public static DateOnly KeepUntil(int lastYear, int years) => new(lastYear + years, 12, 31);

    public static IReadOnlyList<RetentionNote> For(int? lastPayrollYear, int? lastAccountingYear) =>
    [
        new("Ведомости за заплати", Payroll, PayrollYears, lastPayrollYear,
            lastPayrollYear is { } p ? KeepUntil(p, PayrollYears) : null),
        new("Счетоводни регистри и финансови отчети", RegistersAndStatements, RegistersYears, lastAccountingYear,
            lastAccountingYear is { } a ? KeepUntil(a, RegistersYears) : null),
    ];
}
