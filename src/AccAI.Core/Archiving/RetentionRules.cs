namespace AccAI.Core.Archiving;

public sealed record RetentionNote(string Category, NormativeRule Rule, int Years, int? LastYear, DateOnly? KeepUntil);

/// <summary>
/// Minimum retention periods for accounting information. Deleting data from the web server does
/// not end the duty to keep it: the downloaded archive must be kept at least until these dates.
/// </summary>
public static class RetentionRules
{
    private const string Source =
        "Закон за счетоводството (ДВ бр. 95/2015, в сила от 01.01.2016), чл. 12 – прилагането е потвърдено от отговорното лице на 19.12.2026 г.; " +
        "сроковете 50 и 10 години съвпадат и с вторичните източници (kik-info.com, фиш I.V.4; trudipravo.bg)";

    private const string StartRule =
        "Срокът започва на 1 януари на отчетния период, следващ периода, за който се отнасят документите (потвърдено от отговорното лице на 19.12.2026 г.). " +
        "Преди унищожаване се проверяват специалните срокове по ДОПК, КСО и други актове.";

    public static readonly NormativeRule Payroll = new(
        "Ведомости за заплати", null, "ЗСч, чл. 12, ал. 1, т. 1", Source,
        new DateOnly(2016, 1, 1), null, new DateOnly(2026, 12, 19), NormativeConfirmation.ConfirmedByResponsiblePerson, StartRule);

    public static readonly NormativeRule RegistersAndStatements = new(
        "Счетоводни регистри и финансови отчети", null, "ЗСч, чл. 12, ал. 1, т. 2", Source,
        new DateOnly(2016, 1, 1), null, new DateOnly(2026, 12, 19), NormativeConfirmation.ConfirmedByResponsiblePerson, StartRule);

    public const int PayrollYears = 50;
    public const int RegistersYears = 10;

    /// <summary>1 January of the reporting period following the one the information belongs to.</summary>
    public static DateOnly RetentionStartDate(int periodYear) => new(periodYear + 1, 1, 1);

    /// <summary>First day on which the information may be reviewed: start date plus the retention years.</summary>
    public static DateOnly EarliestReviewDate(int periodYear, int years) => RetentionStartDate(periodYear).AddYears(years);

    /// <summary>Last day of the retention period (the day before <see cref="EarliestReviewDate"/>).</summary>
    public static DateOnly KeepUntil(int periodYear, int years) => EarliestReviewDate(periodYear, years).AddDays(-1);

    public static (NormativeRule Rule, int Years) For(Entities.RetentionCategory category) => category switch
    {
        Entities.RetentionCategory.Payroll => (Payroll, PayrollYears),
        _ => (RegistersAndStatements, RegistersYears),
    };

    public static IReadOnlyList<RetentionNote> For(int? lastPayrollYear, int? lastAccountingYear) =>
    [
        new("Ведомости за заплати", Payroll, PayrollYears, lastPayrollYear,
            lastPayrollYear is { } p ? KeepUntil(p, PayrollYears) : null),
        new("Счетоводни регистри и финансови отчети", RegistersAndStatements, RegistersYears, lastAccountingYear,
            lastAccountingYear is { } a ? KeepUntil(a, RegistersYears) : null),
    ];
}
