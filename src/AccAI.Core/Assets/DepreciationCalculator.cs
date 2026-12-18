using AccAI.Core.Documents;
using AccAI.Core.Entities;

namespace AccAI.Core.Assets;

public sealed record DepreciationLine(int Year, int Month, decimal Accounting, decimal Tax);

/// <summary>Straight-line monthly depreciation, starting the month after the asset is put into use.</summary>
public static class DepreciationCalculator
{
    public static decimal MaxTaxRate(TaxCategory c) => c switch
    {
        TaxCategory.I => 4m,
        TaxCategory.II => 30m,
        TaxCategory.III => 10m,
        TaxCategory.IV => 50m,
        TaxCategory.V => 25m,
        TaxCategory.VI => 33.33m,
        TaxCategory.VII => 15m,
        _ => 0,
    };

    /// <summary>Maximum rate of the category, including the 50% ceiling for electric cars acquired from 2026 (чл. 55, ал. 8, § 16).</summary>
    public static decimal MaxTaxRate(FixedAsset a) =>
        a.TaxCategory == TaxCategory.V && a.IsElectricVehicle && a.AcquisitionDate >= new DateOnly(2026, 1, 1)
            ? 50m
            : MaxTaxRate(a.TaxCategory);

    // ---------- Tax depreciable asset threshold (чл. 50, ал. 1, т. 2 ЗКПО) ----------

    /// <summary>
    /// 700 лв. converted at the fixed rate 1.95583 (Закон за въвеждане на еврото в Република България); applies to assets
    /// acquired before 01.01.2027.
    /// </summary>
    public const decimal ThresholdBefore2027 = 357.90m;

    /// <summary>1000 евро for assets acquired on or after 01.01.2027 (§ 1 and § 50 ПЗР на ЗИДЗКПО, ДВ бр. 110 от 08.12.2026).</summary>
    public const decimal ThresholdFrom2027 = 1000m;

    public static decimal TaxDepreciableThreshold(DateOnly acquisitionDate) =>
        acquisitionDate >= new DateOnly(2027, 1, 1) ? ThresholdFrom2027 : ThresholdBefore2027;

    /// <summary>
    /// Whether the asset is a tax depreciable asset. One below the threshold may still be depreciated in the books, but
    /// for tax its accounting depreciation is recognised as it is, so the tax plan equals the accounting plan.
    /// </summary>
    public static bool IsTaxDepreciable(FixedAsset a) => a.Cost >= TaxDepreciableThreshold(a.AcquisitionDate);

    // ---------- Special regime for AI / HPC / server assets (§ 49 ПЗР на ЗИДЗКПО, ДВ бр. 110/2026) ----------

    public const int AiHpcFirstYear = 2027;
    public const int AiHpcLastYear = 2029;

    /// <summary>Everything that stops the special regime from applying to this asset. Empty when it may be applied.</summary>
    public static List<string> AiHpcRegimeErrors(FixedAsset a)
    {
        var errors = new List<string>();
        if (!a.AiHpcRegime) return errors;
        var first = new DateOnly(AiHpcFirstYear, 1, 1);
        if (a.AcquisitionDate < first || a.InUseDate < first)
            errors.Add("Специалният режим за ИИ/високопроизводителни изчисления се прилага само за активи, придобити и въведени в експлоатация на или след 01.01.2027 г.");
        if (a.AcquisitionDate.Year > AiHpcLastYear)
            errors.Add($"Специалният режим се прилага за данъчните {AiHpcFirstYear}–{AiHpcLastYear} г.");
        if (a.AiHpcPurpose == AiHpcPurpose.None || !Enum.IsDefined(a.AiHpcPurpose))
            errors.Add("Посочете предназначението: система с ИИ (чл. 3, т. 1 от Регламент (ЕС) 2024/1689), оборудване за високопроизводителни изчисления или сървърна инфраструктура.");
        if (!a.AiHpcNewAndUnused) errors.Add("Специалният режим се прилага само за нови, неупотребявани, фабрично нови активи.");
        if (!a.AiHpcOtherRegimeNotApplied) errors.Add("Потвърдете, че за актива не се прилага чл. 55, ал. 3 или ал. 7 ЗКПО.");
        if (string.IsNullOrWhiteSpace(a.AiHpcTechnicalSpecification))
            errors.Add("Опишете техническите характеристики, които доказват, че активът е за ИИ, високопроизводителни изчисления или сървърна инфраструктура.");
        if (string.IsNullOrWhiteSpace(a.AiHpcEvidenceReference))
            errors.Add("Посочете документите, доказващи предназначението и техническите характеристики.");
        if (!IsTaxDepreciable(a)) errors.Add("Активът е под прага за данъчен амортизируем актив и не може да ползва специалния режим.");
        return errors;
    }

    /// <summary>Maximum annual tax rate for a given tax year: doubled (up to 100%) in 2027–2029 when the regime is validly claimed.</summary>
    public static decimal MaxTaxRate(FixedAsset a, int taxYear)
    {
        var normal = MaxTaxRate(a);
        if (a.AiHpcRegime && taxYear is >= AiHpcFirstYear and <= AiHpcLastYear && AiHpcRegimeErrors(a).Count == 0)
            return Math.Min(normal * 2m, 100m);
        return normal;
    }

    /// <summary>Highest rate the asset may use in any year; the limit for a user-entered rate.</summary>
    public static decimal MaxAllowedTaxRate(FixedAsset a) => Math.Max(MaxTaxRate(a), MaxTaxRate(a, AiHpcFirstYear));

    public static decimal TaxRate(FixedAsset a) =>
        a.TaxRateOverride is { } r ? Math.Min(r, MaxTaxRate(a)) : MaxTaxRate(a);

    public static decimal TaxRate(FixedAsset a, int taxYear) =>
        a.TaxRateOverride is { } r ? Math.Min(r, MaxTaxRate(a, taxYear)) : MaxTaxRate(a, taxYear);

    public static DateOnly FirstMonth(FixedAsset a)
    {
        var from = a.OpeningDate is { } o && o > a.InUseDate ? o : a.InUseDate;
        return new DateOnly(from.Year, from.Month, 1).AddMonths(1);
    }

    /// <summary>The whole plan, month by month, until both bases are used up or the asset is disposed of.</summary>
    public static List<DepreciationLine> Plan(FixedAsset a)
    {
        var plan = new List<DepreciationLine>();
        var accMonthly = a.UsefulLifeMonths > 0 ? DocumentCalculator.Round((a.Cost - a.SalvageValue) / a.UsefulLifeMonths) : 0;
        var taxDepreciable = IsTaxDepreciable(a);
        decimal accLeft = Math.Max(a.Cost - a.SalvageValue - a.OpeningAccumulated, 0), taxLeft = Math.Max(a.Cost - a.OpeningTaxAccumulated, 0);

        var month = FirstMonth(a);
        while ((accLeft > 0 || taxLeft > 0) && plan.Count < 1200)
        {
            if (a.DisposedDate is { } d && month > new DateOnly(d.Year, d.Month, 1)) break;
            var acc = Math.Min(accMonthly, accLeft);
            // Below the threshold the asset is not a tax depreciable asset: tax follows the books.
            var taxMonthly = taxDepreciable ? DocumentCalculator.Round(a.Cost * TaxRate(a, month.Year) / 100m / 12m) : acc;
            var tax = Math.Min(taxMonthly, taxLeft);
            if (acc == 0 && tax == 0) break;
            plan.Add(new DepreciationLine(month.Year, month.Month, acc, tax));
            accLeft -= acc;
            taxLeft -= tax;
            month = month.AddMonths(1);
        }
        return plan;
    }

    public static decimal TaxUpTo(FixedAsset a, DateOnly date) =>
        a.OpeningTaxAccumulated + Plan(a).Where(l => new DateOnly(l.Year, l.Month, 1) <= date).Sum(l => l.Tax);
}
