namespace AccAI.Core.Closing;

/// <summary>A tax loss balance available for carry-forward, grouped by the year in which it was formed.</summary>
public sealed record TaxLossBalance(int Id, int OriginYear, decimal RemainingAmount);

/// <summary>One oldest-first application of a tax loss in a tax year.</summary>
public sealed record TaxLossUsage(int TaxLossId, int OriginYear, decimal Amount);

/// <summary>The result of applying statutory tax-loss carry-forward rules for one year.</summary>
public sealed record TaxLossCarryForwardResult(
    decimal PositiveTaxResult,
    decimal AvailableLosses,
    decimal DeductionLimit,
    decimal Deducted,
    decimal TaxableProfit,
    IReadOnlyList<TaxLossUsage> Usages);

public static class TaxLossCalculator
{
    /// <summary>
    /// Calculates loss carry-forward. Through tax year 2026 the former five-year rule applies.
    /// From tax year 2027, valid losses remaining at 31.12.2026 are protected by transitional
    /// §48 and the ten-year window; new losses also use the ten-year window. The 70% ceiling
    /// applies only from tax year 2027.
    /// </summary>
    public static TaxLossCarryForwardResult Calculate(int taxYear, decimal positiveTaxResult, IEnumerable<TaxLossBalance> losses)
    {
        if (taxYear < 2000) throw new ArgumentOutOfRangeException(nameof(taxYear));
        var profit = Math.Max(positiveTaxResult, 0m);
        var eligible = losses
            .Where(x => x.RemainingAmount > 0 && x.OriginYear < taxYear && IsEligible(taxYear, x.OriginYear))
            .OrderBy(x => x.OriginYear)
            .ThenBy(x => x.Id)
            .ToList();

        var available = eligible.Sum(x => x.RemainingAmount);
        var limit = profit == 0 ? 0m : taxYear >= 2027 ? DocumentRound(profit * 0.70m) : profit;
        var target = Math.Min(available, limit);
        var left = target;
        var usages = new List<TaxLossUsage>();

        foreach (var loss in eligible)
        {
            if (left <= 0) break;
            var used = Math.Min(loss.RemainingAmount, left);
            if (used <= 0) continue;
            usages.Add(new TaxLossUsage(loss.Id, loss.OriginYear, used));
            left -= used;
        }

        var deducted = target - left;
        return new TaxLossCarryForwardResult(profit, available, limit, deducted, profit - deducted, usages);
    }

    /// <summary>Last tax year available under the rules and the 2026 transitional provision.</summary>
    public static int LastEligibleYear(int originYear) =>
        originYear <= 2020 ? originYear + 5 : originYear + 10;

    public static bool IsEligibleForYear(int taxYear, int originYear)
    {
        if (originYear >= taxYear) return false;
        if (taxYear <= 2026) return taxYear <= originYear + 5;

        // §48 extends only the losses still within the former five-year window at 31.12.2026.
        if (originYear <= 2026 && originYear < 2021) return false;
        return taxYear <= LastEligibleYear(originYear);
    }

    private static bool IsEligible(int taxYear, int originYear) =>
        IsEligibleForYear(taxYear, originYear);

    private static decimal DocumentRound(decimal value) =>
        decimal.Round(value, 2, MidpointRounding.AwayFromZero);
}
