using AccAI.Core.Entities;

namespace AccAI.Core.Documents;

public sealed record VatBreakdown(decimal Rate, decimal NetAmount, decimal VatAmount);

/// <summary>Computes line and document totals. VAT is rounded once per rate, not per line.</summary>
public static class DocumentCalculator
{
    public static decimal Round(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);

    public static decimal LineNet(DocumentLine line) =>
        Round(line.Quantity * line.UnitPrice * (1 - line.DiscountPercent / 100m));

    public static IReadOnlyList<VatBreakdown> Breakdown(Document doc) =>
        doc.Lines
            .GroupBy(l => l.VatRate)
            .OrderByDescending(g => g.Key)
            .Select(g =>
            {
                var net = g.Sum(LineNet);
                return new VatBreakdown(g.Key, net, Round(net * g.Key / 100m));
            })
            .ToList();

    /// <summary>Updates the stored line and document totals.</summary>
    public static void Recalculate(Document doc)
    {
        foreach (var line in doc.Lines) line.NetAmount = LineNet(line);
        var breakdown = Breakdown(doc);
        doc.NetAmount = breakdown.Sum(b => b.NetAmount);
        doc.VatAmount = breakdown.Sum(b => b.VatAmount);
        // Self-assessed VAT is owed to the budget, not to the supplier.
        doc.TotalAmount = doc.IsSelfAssessed ? doc.NetAmount : doc.NetAmount + doc.VatAmount;
    }
}
