namespace AccAI.Core.Payroll;

/// <summary>
/// Contribution rates (percent) and limits for employees under a labour contract, 3rd category of work.
/// Source: ЗБДОО 2026 and КСО. Born before 1960: no УПФ, the whole pension part goes to фонд „Пенсии“.
/// </summary>
public sealed record PayrollRates(
    DateOnly ValidFrom,
    decimal MinimumWage,
    decimal MaxInsurableIncome,
    decimal EePension, decimal ErPension,
    decimal EePensionOld, decimal ErPensionOld,
    decimal EeUpf, decimal ErUpf,
    decimal EeSickness, decimal ErSickness,
    decimal EeUnemployment, decimal ErUnemployment,
    decimal ErGuarantee,
    decimal EeHealth, decimal ErHealth,
    decimal IncomeTax,
    decimal EmployerSickPayPercent)
{
    private static readonly PayrollRates Y2026 = new(
        new DateOnly(2026, 1, 1), MinimumWage: 620.20m, MaxInsurableIncome: 2111.64m,
        EePension: 6.58m, ErPension: 8.22m, EePensionOld: 8.78m, ErPensionOld: 11.02m,
        EeUpf: 2.2m, ErUpf: 2.8m, EeSickness: 1.4m, ErSickness: 2.1m,
        EeUnemployment: 0.4m, ErUnemployment: 0.6m, ErGuarantee: 0m,
        EeHealth: 3.2m, ErHealth: 4.8m, IncomeTax: 10m, EmployerSickPayPercent: 70m);

    /// <summary>Known rate tables, newest last. Add a row when the budget law changes the figures.</summary>
    public static IReadOnlyList<PayrollRates> All { get; } = new[]
    {
        // 2025: amounts in leva converted at 1.95583 (min wage 1077 лв., max 4130 лв.), ГВРС 0.1%.
        Y2026 with { ValidFrom = new DateOnly(2025, 1, 1), MinimumWage = 550.66m, ErGuarantee = 0.1m },
        Y2026,
        // From 1 August 2026 the maximum insurable income is EUR 2 300.
        Y2026 with { ValidFrom = new DateOnly(2026, 8, 1), MaxInsurableIncome = 2300m },
    };

    public static PayrollRates For(DateOnly date) =>
        All.LastOrDefault(r => r.ValidFrom <= date) ?? All[0];
}
