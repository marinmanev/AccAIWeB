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

    /// <summary>
    /// Minimum monthly insurable income under Appendix 1A to the 2026 State Social Security
    /// Budget Act (01.08–31.12.2026), by KID-2025 activity and NKPD qualification group.
    /// Returns null outside this table's effective period or when the input codes are absent.
    /// </summary>
    public static decimal? MinimumInsurableIncome(string? activityCode, string? nkpdCode, DateOnly date, string? position = null)
    {
        if (date < new DateOnly(2026, 8, 1) || date > new DateOnly(2026, 12, 31))
            return null;
        if (string.IsNullOrWhiteSpace(activityCode) || string.IsNullOrWhiteSpace(nkpdCode) ||
            !int.TryParse(nkpdCode[..1], out var group) || group is < 1 or > 9)
            return null;

        var digits = new string(activityCode.Where(char.IsDigit).ToArray());
        var code = digits.Length switch
        {
            4 => digits[..2] + "." + digits[2..],
            3 => digits[..1] + "." + digits[1..],
            _ => digits
        };
        if (code.Length == 0) return null;

        decimal[] standard = [936m, 826m, 771m, 716m, 620.20m, 620.20m, 661m, 661m, 620.20m];
        decimal amount = standard[group - 1];

        // Activity-specific exceptions in Appendix 1A. Codes are matched as KID-2025
        // subdivisions; the more specific exclusions are checked before wider prefixes.
        if (group == 1)
        {
            if (code.StartsWith("10.12")) amount = 1066m;
            else if (code.StartsWith("10.1") || code.StartsWith("10.2")) amount = 1292m;
            else if (code.StartsWith("10.6")) amount = 1084m;
            else if (code.StartsWith("10.81") || code.StartsWith("10.82")) amount = 993m;
            else if (code.StartsWith("10.9")) amount = 975m;
            else if (code.StartsWith("19")) amount = 1532m;
            else if (code.StartsWith("35.2") || code.StartsWith("49.5")) amount = 1270m;
            else if ((code.StartsWith("46") && !code.StartsWith("46.46")) ||
                     (code.StartsWith("47") && !code.StartsWith("47.73") && !code.StartsWith("47.74")) ||
                     code.StartsWith("95.3")) amount = 1129m;
            else if (code.StartsWith("55") || code.StartsWith("56")) amount = 1100m;
            else if (code.StartsWith("51")) amount = 1044m;
            else if (code.StartsWith("64") || code.StartsWith("65") || code.StartsWith("66")) amount = 1381m;
            else if (code.StartsWith("86.1"))
            {
                var job = position ?? "";
                amount = job.Contains("началник клиника", StringComparison.OrdinalIgnoreCase) ? 959m :
                    (job.Contains("медицинска сестра", StringComparison.OrdinalIgnoreCase) ||
                     job.Contains("акушер", StringComparison.OrdinalIgnoreCase) ||
                     job.Contains("рехабилитатор", StringComparison.OrdinalIgnoreCase) ||
                     job.Contains("фелдшер", StringComparison.OrdinalIgnoreCase) ||
                     job.Contains("лаборант", StringComparison.OrdinalIgnoreCase)) ? 936m : 1161m;
            }
        }
        else if (group == 2)
        {
            if (code.StartsWith("19")) amount = 1005m;
            else if (code.StartsWith("55") || code.StartsWith("56")) amount = 836m;
            else if (code.StartsWith("51")) amount = 846m;
        }

        return amount;
    }
}
