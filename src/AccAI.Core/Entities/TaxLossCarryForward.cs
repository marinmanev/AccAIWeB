namespace AccAI.Core.Entities;

/// <summary>
/// One annual corporate tax loss (taxable loss) recorded for a company. Amount is the original
/// loss amount; deductions are kept separately in TaxLossApplication for auditability and reopening.
/// </summary>
public class TaxLossCarryForward
{
    public int Id { get; set; }
    public int CompanyId { get; set; }
    public int OriginYear { get; set; }
    public decimal Amount { get; set; }
    /// <summary>True when this loss was created automatically while closing its origin year.</summary>
    public bool GeneratedBySystem { get; set; }
    /// <summary>Supporting note/source for opening balances entered by an accountant.</summary>
    public string? Note { get; set; }
}

/// <summary>Auditable application of part of a carried-forward tax loss in a particular tax year.</summary>
public class TaxLossApplication
{
    public int Id { get; set; }
    public int CompanyId { get; set; }
    public int TaxLossCarryForwardId { get; set; }
    public int Year { get; set; }
    public decimal Amount { get; set; }
}
