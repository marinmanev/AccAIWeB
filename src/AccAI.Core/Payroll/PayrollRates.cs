namespace AccAI.Core.Payroll;

/// <summary>
/// Thrown when a payroll figure is needed for a date for which AccAI has no verified normative value. Payroll must
/// stop with a clear message instead of reusing the figures of another period.
/// </summary>
public sealed class RegulatoryDataMissingException(string message) : Exception(message);

/// <summary>
/// National minimum monthly wage (МРЗ) by period of effect, each with its official act.
/// Values are for full-time work (8-hour day, 5-day week); part-time pay is proportional (чл. 244 КТ).
/// </summary>
public sealed record MinimumWage(DateOnly ValidFrom, decimal Monthly, decimal? Hourly, string Source, DateOnly LastVerified)
{
    /// <summary>Periods, oldest first. A period ends where the next one starts; the last ends at <see cref="LastConfirmedDate"/>.</summary>
    public static IReadOnlyList<MinimumWage> All { get; } = new[]
    {
        // Hourly minimum for 2025 not entered: not verified against the act.
        new MinimumWage(new DateOnly(2025, 1, 1), 550.66m, null,
            "ПМС за МРЗ от 01.01.2025 г. – 1077 лв., превалутирани по фиксирания курс 1,95583 (номерът на акта и броят на ДВ не са сверени)", new DateOnly(2026, 12, 18)),
        new MinimumWage(new DateOnly(2026, 1, 1), 620.20m, 3.74m,
            "ПМС за определяне размера на МРЗ от 01.01.2026 г. – https://dv.parliament.bg/DVWeb/showMaterialDV.jsp?idMat=238961", new DateOnly(2026, 12, 18)),
        new MinimumWage(new DateOnly(2027, 1, 1), 660m, 3.98m,
            "ПМС № 235 от 29.10.2026 г. (ДВ, бр. 100 от 03.11.2026) – https://dv.parliament.bg/DVWeb/showMaterialDV.jsp?idMat=247238", new DateOnly(2026, 12, 18)),
    };

    /// <summary>Last day covered by a verified act. Later dates are refused until a new act is entered.</summary>
    public static readonly DateOnly LastConfirmedDate = new(2027, 12, 31);

    public static MinimumWage For(DateOnly date)
    {
        if (date < All[0].ValidFrom || date > LastConfirmedDate)
            throw new RegulatoryDataMissingException(
                $"Няма потвърдена минимална работна заплата за {date:dd.MM.yyyy} г. AccAI поддържа периода " +
                $"{All[0].ValidFrom:dd.MM.yyyy} – {LastConfirmedDate:dd.MM.yyyy}; добавете новия нормативен акт, преди да изчислявате.");
        return All.Last(m => m.ValidFrom <= date);
    }
}

/// <summary>
/// Contribution rates (percent) and limits for employees under a labour contract, 3rd category of work, by period of
/// effect. Born before 1960: no УПФ, the whole pension part goes to фонд „Пенсии“. Each period names its source.
/// Dates outside the verified periods are refused (no fallback to the latest table).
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
    decimal EmployerSickPayPercent,
    string Source = "",
    DateOnly LastVerified = default)
{
    private const string Kso = "КСО, чл. 6, ал. 3 и чл. 40, ал. 5; ЗЗО, чл. 40; ЗДДФЛ, чл. 48";
    private static readonly DateOnly Verified = new(2026, 12, 18);

    private static readonly PayrollRates Y2026 = new(
        new DateOnly(2026, 1, 1), MinimumWage: 620.20m, MaxInsurableIncome: 2111.64m,
        EePension: 6.58m, ErPension: 8.22m, EePensionOld: 8.78m, ErPensionOld: 11.02m,
        EeUpf: 2.2m, ErUpf: 2.8m, EeSickness: 1.4m, ErSickness: 2.1m,
        EeUnemployment: 0.4m, ErUnemployment: 0.6m, ErGuarantee: 0m,
        EeHealth: 3.2m, ErHealth: 4.8m, IncomeTax: 10m, EmployerSickPayPercent: 70m,
        Source: "ЗБДОО 2026 (ДВ, бр. 68 от 28.07.2026), чл. 9, т. 1 – МОД 2 111,64 евро за 01.01–31.07.2026; " + Kso +
                " – https://dv.parliament.bg/DVWeb/showMaterialDV.jsp?idMat=244982",
        LastVerified: Verified);

    /// <summary>Verified rate tables, oldest first. Add a row only from a published act (ЗБДОО, КСО, ЗЗО).</summary>
    public static IReadOnlyList<PayrollRates> All { get; } = new[]
    {
        // 2025: amounts in leva converted at 1.95583 (min wage 1077 лв., max 4130 лв.), ГВРС 0.1%.
        Y2026 with
        {
            ValidFrom = new DateOnly(2025, 1, 1), MinimumWage = 550.66m, ErGuarantee = 0.1m,
            Source = "ЗБДОО 2025 – максимален осигурителен доход 4130 лв., ГВРС 0,1%; " + Kso,
        },
        Y2026,
        // From 1 August 2026 the maximum insurable income is EUR 2 300.
        Y2026 with
        {
            ValidFrom = new DateOnly(2026, 8, 1), MaxInsurableIncome = 2300m,
            Source = "ЗБДОО 2026 (ДВ, бр. 68 от 28.07.2026), чл. 9, т. 2 – МОД 2 300 евро за 01.08–31.12.2026; " + Kso +
                     " – https://dv.parliament.bg/DVWeb/showMaterialDV.jsp?idMat=244982",
        },
    };

    /// <summary>
    /// Last day covered by verified contribution rates and limits. The 2027 State Social Security Budget Act was not
    /// confirmed from the State Gazette when this table was last checked, so 2027 payroll is refused until it is entered.
    /// </summary>
    public static readonly DateOnly LastConfirmedDate = new(2026, 12, 31);

    public static PayrollRates For(DateOnly date)
    {
        if (date < All[0].ValidFrom || date > LastConfirmedDate)
            throw new RegulatoryDataMissingException(
                $"Няма потвърдени осигурителни ставки и максимален осигурителен доход за {date:MM.yyyy} г. " +
                $"AccAI поддържа периода {All[0].ValidFrom:dd.MM.yyyy} – {LastConfirmedDate:dd.MM.yyyy}. " +
                "Изчислението е спряно, за да не се използват остарели стойности; въведете ставките от обнародвания ЗБДОО за годината.");
        return All.Last(r => r.ValidFrom <= date);
    }

    /// <summary>Last day the table returned by <see cref="For"/> applies.</summary>
    public DateOnly ValidTo
    {
        get
        {
            var next = All.FirstOrDefault(r => r.ValidFrom > ValidFrom);
            return next is null ? LastConfirmedDate : next.ValidFrom.AddDays(-1);
        }
    }

    /// <summary>
    /// The minimum monthly insurable income that applies to an employee: the verified table for the period, else the
    /// value the accountant entered with its source. Throws when neither exists, so a threshold is never skipped.
    /// </summary>
    public static (decimal Amount, string Source) MinimumInsurableIncomeFor(
        string? activityCode, string? nkpdCode, DateOnly date, string? position, decimal? manualAmount, string? manualSource, string employeeName)
    {
        if (MinimumInsurableIncome(activityCode, nkpdCode, date, position) is { } table)
            return (table, "ЗБДОО 2026, приложение № 1А (01.08–31.12.2026), по КИД на фирмата и група по НКПД");
        if (manualAmount is > 0 && !string.IsNullOrWhiteSpace(manualSource))
        {
            var wage = AccAI.Core.Payroll.MinimumWage.For(date).Monthly;
            if (manualAmount < wage)
                throw new RegulatoryDataMissingException(
                    $"{employeeName}: въведеният минимален осигурителен доход {manualAmount:0.00} е под минималната работна заплата {wage:0.00} за {date:MM.yyyy} г.");
            return (manualAmount.Value, manualSource.Trim());
        }
        var hasTable = date >= new DateOnly(2026, 8, 1) && date <= new DateOnly(2026, 12, 31);
        throw new RegulatoryDataMissingException(hasTable
            ? $"{employeeName}: за {date:MM.yyyy} г. е нужен код по КИД на фирмата и 8-цифрен код по НКПД, за да се определи минималният осигурителен доход по приложение № 1А."
            : $"{employeeName}: AccAI няма проверена таблица на минималните осигурителни доходи за {date:MM.yyyy} г. " +
              "Въведете в картона на служителя минималния осигурителен доход за неговата дейност и квалификационна група и източника (закон, приложение, ред).");
    }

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
