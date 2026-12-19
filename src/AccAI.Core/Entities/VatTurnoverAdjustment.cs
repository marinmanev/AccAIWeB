namespace AccAI.Core.Entities;

/// <summary>Manual classification for annual VAT threshold events not fully represented by a posted invoice.</summary>
public enum VatTurnoverManualDecision
{
    Include = 1,
    Exclude = 2,
    RequiresReview = 3,
}

/// <summary>
/// A documented non-invoice turnover event (for example an advance payment before a tax event,
/// a special turnover category, or a correction). Included amounts are signed tax bases.
/// </summary>
public class VatTurnoverAdjustment
{
    public int Id { get; set; }
    public int CompanyId { get; set; }
    public DateOnly Date { get; set; }
    /// <summary>Signed tax base in EUR; use a negative amount for a correction/reversal.</summary>
    public decimal Amount { get; set; }
    public string Description { get; set; } = "";
    public VatTurnoverManualDecision Decision { get; set; } = VatTurnoverManualDecision.RequiresReview;
    /// <summary>Specific statutory reason for inclusion/exclusion, including treatment of advance payments.</summary>
    public string? LegalBasis { get; set; }
    public string? EvidenceReference { get; set; }
}
