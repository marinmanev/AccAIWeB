using AccAI.Core.Documents;

namespace AccAI.Core.Vat;

/// <summary>The fields of the VAT return (справка-декларация по ЗДДС), named by their cell numbers.</summary>
public sealed class VatReturnFigures
{
    public int SalesCount { get; set; }
    public int PurchaseCount { get; set; }

    public decimal F01 { get; set; } // Общ размер на данъчните основи за облагане с ДДС
    public decimal F20 { get; set; } // Всичко начислен ДДС
    public decimal F11 { get; set; } // Облагаеми доставки 20%
    public decimal F21 { get; set; }
    public decimal F12 { get; set; } // ВОП и доставки по чл. 82, ал. 2-5
    public decimal F22 { get; set; }
    public decimal F23 { get; set; } // ДДС за лично ползване
    public decimal F13 { get; set; } // Облагаеми доставки 9%
    public decimal F24 { get; set; }
    public decimal F14 { get; set; } // 0% по глава трета
    public decimal F15 { get; set; } // ВОД
    public decimal F16 { get; set; } // чл. 140, 146, 173
    public decimal F17 { get; set; } // услуги по чл. 21, ал. 2
    public decimal F18 { get; set; } // чл. 69, ал. 2 и дистанционни продажби
    public decimal F19 { get; set; } // освободени доставки
    public decimal F30 { get; set; } // доставки без право на данъчен кредит
    public decimal F31 { get; set; } // с право на пълен данъчен кредит
    public decimal F41 { get; set; }
    public decimal F32 { get; set; } // с право на частичен данъчен кредит
    public decimal F42 { get; set; }
    public decimal F43 { get; set; } // годишна корекция по чл. 73, ал. 8
    public decimal Coefficient { get; set; } // кл. 33
    public decimal F40 { get; set; } // Общо данъчен кредит
    public decimal F50 { get; set; } // ДДС за внасяне
    public decimal F60 { get; set; } // ДДС за възстановяване
    public decimal F70 { get; set; } // приспаднат по чл. 92, ал. 1
    public decimal F71 { get; set; } // ефективно внесен
    public decimal F80 { get; set; } // възстановяване по чл. 92, ал. 1
    public decimal F81 { get; set; } // по чл. 92, ал. 3
    public decimal F82 { get; set; } // по чл. 92, ал. 4

    /// <summary>The 21 amounts after the counts in DEKLAR.TXT.</summary>
    public decimal[] SalesAndPurchases => new[]
    {
        F01, F20, F11, F21, F12, F22, F23, F13, F24, F14, F15, F16, F17, F18, F19, F30, F31, F41, F32, F42, F43,
    };

    public decimal[] Result => new[] { F40, F50, F60, F70, F71, F80, F81, F82 };
}

public static class VatReturnCalculator
{
    /// <param name="coefficient">Coefficient for partial credit (чл. 73), 0 to 1.</param>
    /// <param name="carriedCredit">Refundable VAT of the previous three periods not yet used (чл. 92, ал. 1).</param>
    public static VatReturnFigures Calculate(IReadOnlyCollection<SalesLedgerRow> sales, IReadOnlyCollection<PurchaseLedgerRow> purchases,
        decimal coefficient = 0, decimal carriedCredit = 0)
    {
        if (coefficient is < 0m or > 1m)
            throw new ArgumentOutOfRangeException(nameof(coefficient), coefficient, "Коефициентът за частичен данъчен кредит трябва да е между 0 и 1.");

        var f = new VatReturnFigures
        {
            SalesCount = sales.Count,
            PurchaseCount = purchases.Count,
            F11 = sales.Sum(r => r.Base20),
            F21 = sales.Sum(r => r.Vat20),
            F12 = sales.Sum(r => r.BaseIntraEuAcq + r.BaseArt82),
            F22 = sales.Sum(r => r.VatAcqAnd82),
            F23 = sales.Sum(r => r.VatPersonalUse),
            F13 = sales.Sum(r => r.Base9),
            F24 = sales.Sum(r => r.Vat9),
            F14 = sales.Sum(r => r.BaseExport),
            F15 = sales.Sum(r => r.BaseIntraEuSupply),
            F16 = sales.Sum(r => r.BaseArt140),
            F17 = sales.Sum(r => r.BaseEuServices),
            F18 = sales.Sum(r => r.BaseDistance),
            F19 = sales.Sum(r => r.BaseExempt),
            F30 = purchases.Sum(r => r.NoCredit),
            F31 = purchases.Sum(r => r.BaseFull),
            F41 = purchases.Sum(r => r.VatFull),
            F32 = purchases.Sum(r => r.BasePartial),
            F42 = purchases.Sum(r => r.VatPartial),
            F43 = purchases.Sum(r => r.AnnualAdjustment),
            Coefficient = coefficient,
        };
        // 01-01 is controlled against 02-10 of the sales ledger; use its statutory column formula.
        f.F01 = sales.Sum(r => r.TotalBase);
        f.F20 = f.F21 + f.F22 + f.F23 + f.F24;
        f.F40 = f.F41 + DocumentCalculator.Round(f.F42 * coefficient) + f.F43;
        f.F50 = Math.Max(f.F20 - f.F40, 0);
        f.F60 = Math.Max(f.F40 - f.F20, 0);
        f.F70 = Math.Min(f.F50, Math.Max(carriedCredit, 0));
        f.F71 = f.F50 - f.F70;
        return f;
    }

    /// <summary>
    /// Refundable VAT is deducted from the VAT payable of the next three periods; what is left after that is refunded (чл. 92, ал. 1).
    /// Returns how much of earlier credit is still available for <paramref name="period"/>.
    /// </summary>
    public static decimal AvailableCredit(IEnumerable<(VatPeriod Period, decimal Refundable, decimal Used)> earlier, VatPeriod period)
    {
        var open = new List<(VatPeriod Period, decimal Left)>();
        foreach (var r in earlier.Where(r => r.Period.Index < period.Index).OrderBy(r => r.Period.Index))
        {
            open.RemoveAll(o => r.Period.Index - o.Period.Index > 3);
            var used = r.Used;
            for (int i = 0; i < open.Count && used > 0; i++)
            {
                var take = Math.Min(open[i].Left, used);
                open[i] = (open[i].Period, open[i].Left - take);
                used -= take;
            }
            if (r.Refundable > 0) open.Add((r.Period, r.Refundable));
        }
        return open.Where(o => period.Index - o.Period.Index <= 3).Sum(o => o.Left);
    }
}
