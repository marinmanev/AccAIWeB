namespace AccAI.Core.Entities;

/// <summary>Whether a tax adjustment is permanent or is expected to reverse in a later tax year.</summary>
public enum TaxDifferenceNature
{
    Permanent = 0,
    Temporary = 1,
}

/// <summary>Direction in which the origin-year tax difference adjusts the accounting result.</summary>
public enum TaxDifferenceDirection
{
    IncreaseTaxableResult = 0,
    DecreaseTaxableResult = 1,
}

/// <summary>
/// A documented permanent or temporary tax difference. Amount is recorded as a positive magnitude;
/// Direction defines whether it increases or decreases the taxable result in OriginYear.
/// </summary>
public class TaxDifference
{
    public int Id { get; set; }
    public int CompanyId { get; set; }
    public int OriginYear { get; set; }
    public string Description { get; set; } = "";
    public TaxDifferenceNature Nature { get; set; }
    public TaxDifferenceDirection Direction { get; set; }
    public decimal Amount { get; set; }
    /// <summary>Expected year in which the temporary difference begins to reverse.</summary>
    public int? ExpectedReversalYear { get; set; }
    /// <summary>Legal provision, accounting entry or other reason for the adjustment.</summary>
    public string? LegalBasis { get; set; }
    /// <summary>Reference to the source invoice, asset card, contract or tax schedule.</summary>
    public string? EvidenceReference { get; set; }
    /// <summary>
    /// Optimistic concurrency token. Raised on every change of the difference and on every reversal saved against
    /// it, so two users cannot record reversals that together exceed the original amount.
    /// </summary>
    public int Revision { get; set; }
}

/// <summary>
/// An actual tax-year reversal of a temporary difference. Direction is derived as the opposite
/// of the origin entry and cannot be selected independently.
/// </summary>
public class TaxDifferenceReversal
{
    public int Id { get; set; }
    public int CompanyId { get; set; }
    public int TaxDifferenceId { get; set; }
    public int Year { get; set; }
    public decimal Amount { get; set; }
    public string? LegalBasis { get; set; }
    public string? EvidenceReference { get; set; }
}
