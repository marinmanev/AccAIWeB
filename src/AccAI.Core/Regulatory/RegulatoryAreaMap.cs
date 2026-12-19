namespace AccAI.Core.Regulatory;

/// <summary>Which normative areas a document belongs to, and which modules of the program each area affects.</summary>
public static class RegulatoryAreaMap
{
    public static string Label(RegulatoryArea a) => a switch
    {
        RegulatoryArea.CorporateIncomeTax => "ЗКПО",
        RegulatoryArea.Vat => "ЗДДС",
        RegulatoryArea.Accounting => "Закон за счетоводството",
        RegulatoryArea.SocialSecurityCode => "КСО",
        RegulatoryArea.LabourCode => "Кодекс на труда",
        RegulatoryArea.PersonalIncomeTax => "ЗДДФЛ",
        RegulatoryArea.OrdinanceN18 => "Наредба Н-18",
        RegulatoryArea.SocialSecurityOrdinances => "Осигурителни наредби",
        RegulatoryArea.MinimumWage => "Минимална работна заплата",
        RegulatoryArea.InsuranceThresholds => "Минимални и максимални осигурителни прагове",
        RegulatoryArea.Depreciation => "Амортизации",
        RegulatoryArea.TaxReliefAndLosses => "Данъчни облекчения и пренасяне на загуби",
        RegulatoryArea.SaftAndNra => "SAF-T и изисквания на НАП",
        _ => "Други актове за счетоводството и ТРЗ",
    };

    public static string Label(AppModule m) => m switch
    {
        AppModule.Vat => "ДДС",
        AppModule.CorporateTax => "Корпоративен данък",
        AppModule.Payroll => "Заплати (ТРЗ)",
        AppModule.Hr => "Персонал (HR)",
        AppModule.Accounting => "Счетоводство",
        AppModule.FixedAssets => "Дълготрайни активи",
        AppModule.Saft => "SAF-T",
        AppModule.PersonalIncomeTax => "ДДФЛ",
        AppModule.FiscalDevices => "Фискални устройства / продажби",
        AppModule.Closing => "Годишно приключване",
        _ => m.ToString(),
    };

    /// <summary>Modules affected by a change in an area, with what usually has to be checked there.</summary>
    public static IReadOnlyList<(AppModule Module, string WhatToChange)> Modules(RegulatoryArea area) => area switch
    {
        RegulatoryArea.Vat => [(AppModule.Vat, "Ставки, прагове за регистрация, срокове, дневници и справка-декларация (VatService, VatRegistrationRules, VatReturnCalculator).")],
        RegulatoryArea.CorporateIncomeTax => [(AppModule.CorporateTax, "Годишен данъчен финансов резултат, данъчни разлики, ставка (ClosingService, TaxDifferenceRegisterValidator)."),
                                              (AppModule.Closing, "Проверки при годишното приключване.")],
        RegulatoryArea.Accounting => [(AppModule.Accounting, "Сметкоплан, документи, срокове за съхранение (LedgerService, RetentionRules)."),
                                      (AppModule.Closing, "Годишно приключване и финансови отчети.")],
        RegulatoryArea.SocialSecurityCode => [(AppModule.Payroll, "Осигурителни вноски, болнични от работодателя, Д1/Д6 (PayrollCalculator, PayrollRates, NapPayrollFiles).")],
        RegulatoryArea.LabourCode => [(AppModule.Hr, "Трудови договори, отпуски, работно време (Employee, Absence)."),
                                      (AppModule.Payroll, "Начисления по КТ (стаж, отпуск, извънреден труд).")],
        RegulatoryArea.PersonalIncomeTax => [(AppModule.PersonalIncomeTax, "Данък по чл. 42 ЗДДФЛ, облекчения."),
                                             (AppModule.Payroll, "Удръжка на данък във фиша.")],
        RegulatoryArea.OrdinanceN18 => [(AppModule.FiscalDevices, "Продажби в брой, фискални бонове, отчитане по Н-18 (DocumentService).")],
        RegulatoryArea.SocialSecurityOrdinances => [(AppModule.Payroll, "Осигурителен доход, декларации Д1/Д6.")],
        RegulatoryArea.MinimumWage => [(AppModule.Payroll, "Нова версия на MINIMUM_WAGE_MONTHLY / MINIMUM_WAGE_HOURLY."),
                                       (AppModule.Hr, "Проверка на договорите със заплата под новата МРЗ.")],
        RegulatoryArea.InsuranceThresholds => [(AppModule.Payroll, "Нова версия на MAX_INSURABLE_INCOME и минималните осигурителни доходи по дейности.")],
        RegulatoryArea.Depreciation => [(AppModule.FixedAssets, "Данъчни амортизационни норми и праг за ДМА (DepreciationCalculator)."),
                                        (AppModule.CorporateTax, "Данъчни разлики от амортизации.")],
        RegulatoryArea.TaxReliefAndLosses => [(AppModule.CorporateTax, "Пренасяне на загуби и данъчни облекчения (TaxLossCarryForward).")],
        RegulatoryArea.SaftAndNra => [(AppModule.Saft, "Схема, номенклатури и срокове на SAF-T (SaftExporter, NapSchemaStore).")],
        _ => [(AppModule.Accounting, "Да се прецени от отговорното лице.")],
    };

    private static readonly (RegulatoryArea Area, string[] Keys)[] Keywords =
    [
        (RegulatoryArea.CorporateIncomeTax, ["корпоративното подоходно облагане", "зкпо"]),
        (RegulatoryArea.Vat, ["данък върху добавената стойност", "зддс", "ддс"]),
        (RegulatoryArea.Accounting, ["закона за счетоводството", "закон за счетоводството", "счетоводни стандарти"]),
        (RegulatoryArea.SocialSecurityCode, ["кодекса за социалното осигуряване", "кодекс за социалното осигуряване"]),
        (RegulatoryArea.LabourCode, ["кодекса на труда", "кодекс на труда"]),
        (RegulatoryArea.PersonalIncomeTax, ["данъците върху доходите на физическите лица", "зддфл"]),
        (RegulatoryArea.OrdinanceN18, ["н-18", "фискални устройства", "регистриране и отчитане на продажби"]),
        (RegulatoryArea.SocialSecurityOrdinances, ["осигурителния стаж", "осигурителния доход", "обществено осигуряване", "наредба за пенсиите"]),
        (RegulatoryArea.MinimumWage, ["минималната работна заплата", "минимална работна заплата"]),
        (RegulatoryArea.InsuranceThresholds, ["бюджета на държавното обществено осигуряване", "максималния месечен размер на осигурителния доход", "минималния осигурителен доход", "бюджета на националната здравноосигурителна каса"]),
        (RegulatoryArea.Depreciation, ["амортизац"]),
        (RegulatoryArea.TaxReliefAndLosses, ["пренасяне на данъчна загуба", "данъчни облекчения", "данъчна загуба"]),
        (RegulatoryArea.SaftAndNra, ["saf-t", "стандартен одиторски файл", "данъчно-осигурителния процесуален кодекс", "национална агенция за приходите"]),
    ];

    /// <summary>
    /// Areas a document belongs to, by keywords in its title (and optionally its text). An empty list means the
    /// document is not relevant to accounting or payroll. Matching is deliberately literal: no guessing.
    /// </summary>
    public static List<RegulatoryArea> Classify(string title, string? text = null)
    {
        var hay = (title + "\n" + (text is null ? "" : text[..Math.Min(text.Length, 4000)])).ToLowerInvariant();
        var result = new List<RegulatoryArea>();
        foreach (var (area, keys) in Keywords)
        {
            foreach (var key in keys)
            {
                // Short acronyms only match as whole words, so "ддс" does not match inside another word.
                var found = key.Length <= 5 ? ContainsWord(hay, key) : hay.Contains(key);
                if (found) { result.Add(area); break; }
            }
        }
        return result;
    }

    private static bool ContainsWord(string hay, string word)
    {
        var i = 0;
        while ((i = hay.IndexOf(word, i, StringComparison.Ordinal)) >= 0)
        {
            var before = i == 0 || !char.IsLetter(hay[i - 1]);
            var after = i + word.Length >= hay.Length || !char.IsLetter(hay[i + word.Length]);
            if (before && after) return true;
            i += word.Length;
        }
        return false;
    }

    public static string Join(IEnumerable<RegulatoryArea> areas) => string.Join(",", areas.Select(a => (int)a));

    public static List<RegulatoryArea> Parse(string? areas) =>
        string.IsNullOrWhiteSpace(areas) ? [] :
        areas.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(s => (RegulatoryArea)int.Parse(s)).ToList();
}
