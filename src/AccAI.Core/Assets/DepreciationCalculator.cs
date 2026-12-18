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

    public static decimal MaxTaxRate(FixedAsset a) =>
        a.TaxCategory == TaxCategory.V && a.IsElectricVehicle && a.AcquisitionDate >= new DateOnly(2026, 1, 1)
            ? 50m
            : MaxTaxRate(a.TaxCategory);

    public static decimal TaxRate(FixedAsset a) =>
        a.TaxRateOverride is { } r ? Math.Min(r, MaxTaxRate(a)) : MaxTaxRate(a);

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
        var taxMonthly = DocumentCalculator.Round(a.Cost * TaxRate(a) / 100m / 12m);
        decimal accLeft = Math.Max(a.Cost - a.SalvageValue - a.OpeningAccumulated, 0), taxLeft = Math.Max(a.Cost - a.OpeningTaxAccumulated, 0);

        var month = FirstMonth(a);
        while ((accLeft > 0 || taxLeft > 0) && plan.Count < 1200)
        {
            if (a.DisposedDate is { } d && month > new DateOnly(d.Year, d.Month, 1)) break;
            var acc = Math.Min(accMonthly, accLeft);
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
