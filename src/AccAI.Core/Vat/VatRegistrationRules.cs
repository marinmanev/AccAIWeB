namespace AccAI.Core.Vat;

public enum Article97gState
{
    /// <summary>The person is already registered under ZDDS; no separate application.</summary>
    AlreadyRegistered,
    /// <summary>The deadline has not passed yet.</summary>
    Due,
    /// <summary>The deadline has passed.</summary>
    Overdue,
}

public sealed record EuSmeSchemeCheck(bool UnionLimitMet, IReadOnlyList<string> Reasons, IReadOnlyList<string> NotChecked);

public sealed record Article97gCheck(Article97gState State, DateOnly ChargeableEventDate, DateOnly ApplicationDeadline, string Message);

/// <summary>
/// VAT registration rules that are separate from the national turnover threshold.
/// Each kind of registration is a separate rule: the national threshold (art. 96), the
/// mandatory registration before a taxable supply of a new building or regulated plot (art. 97g)
/// and the Union turnover limit for the EU small-enterprise scheme (art. 168e).
/// </summary>
public static class VatRegistrationRules
{
    public static readonly DateOnly LastVerified = new(2026, 12, 18);

    /// <summary>Threshold for 2026 and its legal basis.</summary>
    public static readonly NormativeRule National2026 = new(
        "Национален праг за задължителна регистрация",
        51130m,
        "чл. 96, ал. 1 и ал. 6, т. 1; чл. 103, т. 1; чл. 168в ЗДДС",
        "ЗИД на ЗДДС, ДВ бр. 115 от 30.12.2025 г. (в сила от 01.01.2026 г.); потвърдено от отговорното лице по официалните публикации в ДВ на 19.12.2026 г.",
        new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31), new DateOnly(2026, 12, 19),
        NormativeConfirmation.ConfirmedByResponsiblePerson);

    private static NormativeRule NationalFrom2027(int year, decimal amount) => new(
        "Национален праг за задължителна регистрация",
        amount,
        "чл. 96, ал. 7 ЗДДС (нова), чл. 168в ЗДДС",
        "ЗИД на ЗДДС, ДВ бр. 110 от 08.12.2026 г., https://dv.parliament.bg/DVWeb/showMaterialDV.jsp?idMat=248036",
        new DateOnly(year, 1, 1), new DateOnly(year, 12, 31), LastVerified,
        NormativeConfirmation.OfficialText,
        year == 2027
            ? "Законът няма преходно правило за лица, регистрирани през 2026 г. на прага от 51 130 €; позиция на НАП не е публикувана."
            : null);

    public static NormativeRule NationalThreshold(int year) => year switch
    {
        2026 => National2026,
        2027 => NationalFrom2027(2027, 60000m),
        2028 => NationalFrom2027(2028, 70000m),
        2029 => NationalFrom2027(2029, 75000m),
        _ => throw new ArgumentOutOfRangeException(nameof(year),
            "Годишният праг за регистрация по ДДС е въведен само за 2026–2029 г."),
    };

    /// <summary>Union annual turnover limit for the EU small-enterprise (SME) scheme.</summary>
    public static readonly NormativeRule UnionTurnoverLimit = new(
        "Годишен оборот в Съюза за режима за малки предприятия в ЕС",
        100000m,
        "чл. 168е и чл. 168в, ал. 11 ЗДДС; чл. 284, пар. 2 от Директива 2006/112/ЕО (изм. с Директива (ЕС) 2020/285)",
        "ЗИД на ЗДДС, ДВ бр. 115 от 30.12.2025 г.; сверено по kik-info.com и trudipravo.bg, официалният текст не е прочетен",
        new DateOnly(2026, 1, 1), null, LastVerified,
        NormativeConfirmation.SecondarySources,
        "AccAI не изчислява оборота в Съюза автоматично: нужни са доставките с място на изпълнение във всички държави членки.");

    /// <summary>Mandatory registration before a taxable supply of a new building or regulated plot.</summary>
    public static readonly NormativeRule Article97g = new(
        "Задължителна регистрация при облагаема доставка на нова сграда или урегулиран поземлен имот",
        null,
        "чл. 97г ЗДДС (нов)",
        "ЗИД на ЗДДС, ДВ бр. 110 от 08.12.2026 г., https://dv.parliament.bg/DVWeb/showMaterialDV.jsp?idMat=248036",
        new DateOnly(2027, 1, 1), null, LastVerified,
        NormativeConfirmation.OfficialText,
        "При авансово плащане по предварителен договор срокът тече от първото плащане; потвърдете с текста на закона.");

    public const int Article97gDaysBeforeChargeableEvent = 7;

    /// <summary>
    /// Union limit check. Returns true only when the turnover strictly exceeds 100 000 €.
    /// </summary>
    public static bool ExceedsUnionTurnoverLimit(decimal unionAnnualTurnover)
    {
        if (unionAnnualTurnover < 0m)
            throw new ArgumentOutOfRangeException(nameof(unionAnnualTurnover), "Оборотът не може да е отрицателен.");
        return unionAnnualTurnover > UnionTurnoverLimit.Amount!.Value;
    }

    /// <summary>
    /// Union turnover condition of the EU small-enterprise scheme: the Union annual turnover must not exceed
    /// 100 000 € in the previous nor in the current calendar year. This is a separate rule from the Bulgarian
    /// national registration threshold. The conditions of each member state where the exemption is used
    /// (its national threshold, prior notification, the -EX number) are not checked here and are reported as such.
    /// </summary>
    public static EuSmeSchemeCheck CheckEuSmeScheme(decimal previousYearUnionTurnover, decimal currentYearUnionTurnover)
    {
        var reasons = new List<string>();
        if (ExceedsUnionTurnoverLimit(previousYearUnionTurnover))
            reasons.Add($"Оборотът в Съюза за предходната година ({previousYearUnionTurnover:N2} €) надхвърля {UnionTurnoverLimit.Amount:N0} €.");
        if (ExceedsUnionTurnoverLimit(currentYearUnionTurnover))
            reasons.Add($"Оборотът в Съюза за текущата година ({currentYearUnionTurnover:N2} €) надхвърля {UnionTurnoverLimit.Amount:N0} €.");
        return new EuSmeSchemeCheck(reasons.Count == 0, reasons,
        [
            "Националният праг на всяка държава членка, в която се ползва освобождаването.",
            "Предварителното уведомление и идентификационният номер с окончание „-EX“.",
        ]);
    }

    /// <summary>
    /// Art. 97g deadline: the application is filed no later than 7 days before the tax becomes
    /// chargeable for the supply. This does not depend on turnover and is separate from art. 96.
    /// </summary>
    public static Article97gCheck CheckArticle97g(DateOnly chargeableEventDate, bool isVatRegistered, DateOnly today)
    {
        if (chargeableEventDate < Article97g.EffectiveFrom)
            throw new ArgumentOutOfRangeException(nameof(chargeableEventDate),
                "Чл. 97г ЗДДС е в сила от 01.01.2027 г. и не се прилага за по-ранно данъчно събитие.");
        var deadline = chargeableEventDate.AddDays(-Article97gDaysBeforeChargeableEvent);
        if (isVatRegistered)
            return new(Article97gState.AlreadyRegistered, chargeableEventDate, deadline,
                "Фирмата е регистрирана по ЗДДС; отделно заявление по чл. 97г не се подава.");
        if (today > deadline)
            return new(Article97gState.Overdue, chargeableEventDate, deadline,
                $"Срокът по чл. 97г е изтекъл на {deadline:dd.MM.yyyy}. Потърсете консултация преди доставката.");
        return new(Article97gState.Due, chargeableEventDate, deadline,
            $"Заявлението по чл. 97г трябва да е подадено до {deadline:dd.MM.yyyy} включително, независимо от оборота.");
    }
}
