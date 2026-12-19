using AccAI.Core.Payroll;
using AccAI.Core.Vat;

namespace AccAI.Core.Regulatory;

/// <summary>A known normative parameter: its code, name, unit and area.</summary>
public sealed record RuleDefinition(string Code, string Name, string Unit, RegulatoryArea Area);

/// <summary>
/// The normative parameters the program knows, and the baseline versions taken from the verified static tables of
/// the audit (PayrollRates, MinimumWage, VatRegistrationRules, DepreciationCalculator). The baseline is loaded once
/// into the versioned rule store; every later change is a new version approved by a person.
/// </summary>
public static class RuleCatalog
{
    public const string MinimumWageMonthly = "MINIMUM_WAGE_MONTHLY";
    public const string MinimumWageHourly = "MINIMUM_WAGE_HOURLY";
    public const string MaxInsurableIncome = "MAX_INSURABLE_INCOME";
    public const string PensionEmployee = "SSC_PENSION_EE";
    public const string PensionEmployer = "SSC_PENSION_ER";
    public const string PensionOldEmployee = "SSC_PENSION_BEFORE_1960_EE";
    public const string PensionOldEmployer = "SSC_PENSION_BEFORE_1960_ER";
    public const string UpfEmployee = "SSC_UPF_EE";
    public const string UpfEmployer = "SSC_UPF_ER";
    public const string SicknessEmployee = "SSC_SICKNESS_EE";
    public const string SicknessEmployer = "SSC_SICKNESS_ER";
    public const string UnemploymentEmployee = "SSC_UNEMPLOYMENT_EE";
    public const string UnemploymentEmployer = "SSC_UNEMPLOYMENT_ER";
    public const string GuaranteeEmployer = "SSC_GUARANTEE_ER";
    public const string HealthEmployee = "HEALTH_EE";
    public const string HealthEmployer = "HEALTH_ER";
    public const string IncomeTaxRate = "PIT_RATE";
    public const string EmployerSickPayPercent = "EMPLOYER_SICK_PAY_PERCENT";
    public const string VatRegistrationThreshold = "VAT_REGISTRATION_THRESHOLD";
    public const string VatUnionTurnoverLimit = "VAT_UNION_TURNOVER_LIMIT";
    public const string TaxFixedAssetThreshold = "ZKPO_FIXED_ASSET_THRESHOLD";

    public static readonly IReadOnlyList<RuleDefinition> All =
    [
        new(MinimumWageMonthly, "Минимална месечна работна заплата", "EUR", RegulatoryArea.MinimumWage),
        new(MinimumWageHourly, "Минимална часова работна заплата", "EUR/h", RegulatoryArea.MinimumWage),
        new(MaxInsurableIncome, "Максимален месечен осигурителен доход", "EUR", RegulatoryArea.InsuranceThresholds),
        new(PensionEmployee, "Фонд „Пенсии“, работник (родени след 1959 г.)", "%", RegulatoryArea.SocialSecurityCode),
        new(PensionEmployer, "Фонд „Пенсии“, работодател (родени след 1959 г.)", "%", RegulatoryArea.SocialSecurityCode),
        new(PensionOldEmployee, "Фонд „Пенсии“, работник (родени преди 1960 г.)", "%", RegulatoryArea.SocialSecurityCode),
        new(PensionOldEmployer, "Фонд „Пенсии“, работодател (родени преди 1960 г.)", "%", RegulatoryArea.SocialSecurityCode),
        new(UpfEmployee, "ДЗПО (УПФ), работник", "%", RegulatoryArea.SocialSecurityCode),
        new(UpfEmployer, "ДЗПО (УПФ), работодател", "%", RegulatoryArea.SocialSecurityCode),
        new(SicknessEmployee, "Фонд „ОЗМ“, работник", "%", RegulatoryArea.SocialSecurityCode),
        new(SicknessEmployer, "Фонд „ОЗМ“, работодател", "%", RegulatoryArea.SocialSecurityCode),
        new(UnemploymentEmployee, "Фонд „Безработица“, работник", "%", RegulatoryArea.SocialSecurityCode),
        new(UnemploymentEmployer, "Фонд „Безработица“, работодател", "%", RegulatoryArea.SocialSecurityCode),
        new(GuaranteeEmployer, "ГВРС, работодател", "%", RegulatoryArea.SocialSecurityCode),
        new(HealthEmployee, "Здравно осигуряване, работник", "%", RegulatoryArea.SocialSecurityCode),
        new(HealthEmployer, "Здравно осигуряване, работодател", "%", RegulatoryArea.SocialSecurityCode),
        new(IncomeTaxRate, "Данък върху доходите от трудови правоотношения", "%", RegulatoryArea.PersonalIncomeTax),
        new(EmployerSickPayPercent, "Обезщетение от работодателя за първите 2 дни болничен", "%", RegulatoryArea.SocialSecurityCode),
        new(VatRegistrationThreshold, "Праг за задължителна регистрация по ЗДДС", "EUR", RegulatoryArea.Vat),
        new(VatUnionTurnoverLimit, "Годишен оборот в Съюза (режим за малки предприятия в ЕС)", "EUR", RegulatoryArea.Vat),
        new(TaxFixedAssetThreshold, "Стойностен праг за данъчен ДМА", "EUR", RegulatoryArea.Depreciation),
    ];

    public static RuleDefinition? Find(string code) => All.FirstOrDefault(d => d.Code == code);

    /// <summary>The codes that together make one payroll rate table.</summary>
    public static readonly IReadOnlyList<string> PayrollCodes =
    [
        MaxInsurableIncome, PensionEmployee, PensionEmployer, PensionOldEmployee, PensionOldEmployer, UpfEmployee, UpfEmployer,
        SicknessEmployee, SicknessEmployer, UnemploymentEmployee, UnemploymentEmployer, GuaranteeEmployer,
        HealthEmployee, HealthEmployer, IncomeTaxRate, EmployerSickPayPercent,
    ];

    public static decimal PayrollValue(PayrollRates r, string code) => code switch
    {
        MaxInsurableIncome => r.MaxInsurableIncome,
        PensionEmployee => r.EePension,
        PensionEmployer => r.ErPension,
        PensionOldEmployee => r.EePensionOld,
        PensionOldEmployer => r.ErPensionOld,
        UpfEmployee => r.EeUpf,
        UpfEmployer => r.ErUpf,
        SicknessEmployee => r.EeSickness,
        SicknessEmployer => r.ErSickness,
        UnemploymentEmployee => r.EeUnemployment,
        UnemploymentEmployer => r.ErUnemployment,
        GuaranteeEmployer => r.ErGuarantee,
        HealthEmployee => r.EeHealth,
        HealthEmployer => r.ErHealth,
        IncomeTaxRate => r.IncomeTax,
        EmployerSickPayPercent => r.EmployerSickPayPercent,
        _ => throw new ArgumentOutOfRangeException(nameof(code)),
    };

    public static PayrollRates WithPayrollValue(PayrollRates r, string code, decimal v) => code switch
    {
        MaxInsurableIncome => r with { MaxInsurableIncome = v },
        PensionEmployee => r with { EePension = v },
        PensionEmployer => r with { ErPension = v },
        PensionOldEmployee => r with { EePensionOld = v },
        PensionOldEmployer => r with { ErPensionOld = v },
        UpfEmployee => r with { EeUpf = v },
        UpfEmployer => r with { ErUpf = v },
        SicknessEmployee => r with { EeSickness = v },
        SicknessEmployer => r with { ErSickness = v },
        UnemploymentEmployee => r with { EeUnemployment = v },
        UnemploymentEmployer => r with { ErUnemployment = v },
        GuaranteeEmployer => r with { ErGuarantee = v },
        HealthEmployee => r with { EeHealth = v },
        HealthEmployer => r with { ErHealth = v },
        IncomeTaxRate => r with { IncomeTax = v },
        EmployerSickPayPercent => r with { EmployerSickPayPercent = v },
        _ => throw new ArgumentOutOfRangeException(nameof(code)),
    };

    public const string BaselineActor = "Базови данни (AUDIT_REMEDIATION_REPORT, проверено 18.12.2026)";

    /// <summary>
    /// Baseline versions from the verified static tables. Each carries its source text as in the audit report.
    /// Rows without an official text read are marked as such in <see cref="RegulatoryRule.Confirmation"/>.
    /// </summary>
    public static List<RegulatoryRule> Baseline(DateTime now)
    {
        var list = new List<RegulatoryRule>();
        void Add(string code, decimal value, DateOnly from, DateOnly? to, string act, string article, string gazette, string url, string confirmation, DateOnly? published = null)
        {
            var d = Find(code)!;
            list.Add(new RegulatoryRule
            {
                RuleCode = code, RuleName = d.Name, Category = d.Area, Value = value, Unit = d.Unit,
                ValidFrom = from, ValidTo = to, PublishedAt = published, GazetteIssue = gazette, LegalAct = act, LegalArticle = article,
                SourceUrl = url, ApprovalStatus = RegulatoryApprovalStatus.Active, ApprovedBy = BaselineActor, ApprovedAt = now,
                ActivatedAt = now, Confirmation = confirmation, CreatedBy = BaselineActor, CreatedAt = now,
            });
        }

        const string official = "Официален текст (ДВ)";
        const string secondary = "Вторични източници; официалният текст не е прочетен";

        // Minimum wage: one version per period, each ending where the next starts.
        var wages = MinimumWage.All;
        for (var i = 0; i < wages.Count; i++)
        {
            var w = wages[i];
            var to = i + 1 < wages.Count ? wages[i + 1].ValidFrom.AddDays(-1) : MinimumWage.LastConfirmedDate;
            var url = ExtractUrl(w.Source);
            var conf = url.Length > 0 ? official : secondary;
            Add(MinimumWageMonthly, w.Monthly, w.ValidFrom, to, w.Source, "", GazetteFrom(w.Source), url, conf);
            if (w.Hourly is decimal h) Add(MinimumWageHourly, h, w.ValidFrom, to, w.Source, "", GazetteFrom(w.Source), url, conf);
        }

        // Payroll rate tables: every code for every verified period.
        foreach (var r in PayrollRates.All)
        {
            var url = ExtractUrl(r.Source);
            foreach (var code in PayrollCodes)
                Add(code, PayrollValue(r, code), r.ValidFrom, r.ValidTo, r.Source, code == MaxInsurableIncome ? "ЗБДОО, чл. 9" : "КСО, чл. 6, ал. 3; ЗЗО, чл. 40; ЗДДФЛ, чл. 48",
                    GazetteFrom(r.Source), url, url.Length > 0 ? official : secondary);
        }

        foreach (var year in new[] { 2026, 2027, 2028, 2029 })
        {
            var n = VatRegistrationRules.NationalThreshold(year);
            Add(VatRegistrationThreshold, n.Amount!.Value, n.EffectiveFrom, n.EffectiveTo, n.Source, n.Article, GazetteFrom(n.Source), ExtractUrl(n.Source),
                n.Confirmation == NormativeConfirmation.OfficialText ? official : secondary);
        }
        var u = VatRegistrationRules.UnionTurnoverLimit;
        Add(VatUnionTurnoverLimit, u.Amount!.Value, u.EffectiveFrom, u.EffectiveTo, u.Source, u.Article, GazetteFrom(u.Source), ExtractUrl(u.Source), secondary);

        Add(TaxFixedAssetThreshold, Assets.DepreciationCalculator.ThresholdBefore2027, new DateOnly(2025, 1, 1), new DateOnly(2026, 12, 31),
            "ЗКПО (700 лв., превалутирани по 1,95583)", "чл. 50 ЗКПО", "", "", secondary);
        Add(TaxFixedAssetThreshold, Assets.DepreciationCalculator.ThresholdFrom2027, new DateOnly(2027, 1, 1), null,
            "ЗИД на ЗКПО, ДВ бр. 110 от 08.12.2026 г.", "чл. 50 ЗКПО", "бр. 110/08.12.2026",
            "https://dv.parliament.bg/DVWeb/showMaterialDV.jsp?idMat=248012", official, new DateOnly(2026, 12, 8));

        // Versions are numbered per code in the order they were added.
        foreach (var g in list.GroupBy(r => r.RuleCode))
        {
            var v = 1;
            foreach (var r in g.OrderBy(r => r.ValidFrom)) r.Version = v++;
        }
        return list;
    }

    private static string ExtractUrl(string text)
    {
        var i = text.IndexOf("https://", StringComparison.Ordinal);
        if (i < 0) return "";
        var end = text.IndexOfAny([' ', ';', ')', ','], i);
        return end < 0 ? text[i..] : text[i..end];
    }

    private static string GazetteFrom(string text)
    {
        var m = System.Text.RegularExpressions.Regex.Match(text, @"бр\.\s*(\d+)\s*от\s*(\d{2}\.\d{2}\.\d{4})");
        return m.Success ? $"бр. {m.Groups[1].Value}/{m.Groups[2].Value}" : "";
    }
}
