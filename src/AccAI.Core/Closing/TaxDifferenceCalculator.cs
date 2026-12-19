using AccAI.Core.Entities;

namespace AccAI.Core.Closing;

public sealed record TaxDifferenceAmount(
    int Id,
    int OriginYear,
    TaxDifferenceNature Nature,
    TaxDifferenceDirection Direction,
    decimal Amount);

public sealed record TaxDifferenceReversalAmount(
    int Id,
    int TaxDifferenceId,
    int Year,
    decimal Amount);

public sealed record TaxDifferenceYearTotals(
    decimal Increases,
    decimal Decreases,
    decimal NetAdjustment,
    decimal TemporaryDifferenceOriginAmount,
    decimal TemporaryDifferenceReversedAmount);

/// <summary>
/// Applies documented tax differences to a tax year. Temporary differences are reversed
/// only when a separate, evidenced reversal entry is recorded; no deferred tax asset/liability
/// is calculated by this class.
/// </summary>
public static class TaxDifferenceCalculator
{
    public static TaxDifferenceYearTotals Calculate(
        int year,
        IEnumerable<TaxDifferenceAmount> differences,
        IEnumerable<TaxDifferenceReversalAmount> reversals)
    {
        if (year < 2000) throw new ArgumentOutOfRangeException(nameof(year));

        var entries = differences.ToList();
        var byId = entries.ToDictionary(x => x.Id);
        var reversalsForYear = reversals.Where(x => x.Year == year).ToList();

        decimal increases = 0m;
        decimal decreases = 0m;
        decimal temporaryOrigins = 0m;
        decimal reversed = 0m;

        foreach (var item in entries.Where(x => x.OriginYear == year))
        {
            if (item.Amount <= 0m) throw new ArgumentOutOfRangeException(nameof(differences), "Tax difference amounts must be positive.");
            if (item.Nature == TaxDifferenceNature.Temporary) temporaryOrigins += item.Amount;
            if (item.Direction == TaxDifferenceDirection.IncreaseTaxableResult) increases += item.Amount;
            else decreases += item.Amount;
        }

        foreach (var item in reversalsForYear)
        {
            if (!byId.TryGetValue(item.TaxDifferenceId, out var origin))
                throw new InvalidOperationException($"Tax difference {item.TaxDifferenceId} for reversal {item.Id} does not exist.");
            if (origin.Nature != TaxDifferenceNature.Temporary)
                throw new InvalidOperationException($"Permanent tax difference {origin.Id} cannot have reversals.");
            if (item.Year <= origin.OriginYear || item.Amount <= 0m)
                throw new InvalidOperationException($"Invalid reversal amount or year for tax difference {origin.Id}.");

            reversed += item.Amount;
            if (origin.Direction == TaxDifferenceDirection.IncreaseTaxableResult)
                decreases += item.Amount;
            else
                increases += item.Amount;
        }

        return new TaxDifferenceYearTotals(
            increases,
            decreases,
            increases - decreases,
            temporaryOrigins,
            reversed);
    }
}
