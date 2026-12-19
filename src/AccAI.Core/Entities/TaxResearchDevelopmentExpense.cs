namespace AccAI.Core.Entities;

/// <summary>Type of research and development activity for ZKPO art. 69 and the supplemental §143 definition.</summary>
public enum ResearchDevelopmentActivityKind
{
    FundamentalResearch,
    AppliedResearch,
    Development,
}

/// <summary>
/// A documented R&D cost registered for one corporate tax year. The record captures the statutory
/// conditions required for the additional 25% deduction under ZKPO art. 69(1).
/// </summary>
public class TaxResearchDevelopmentExpense
{
    public int Id { get; set; }
    public int CompanyId { get; set; }
    public int Year { get; set; }
    public string Description { get; set; } = "";
    public ResearchDevelopmentActivityKind ActivityKind { get; set; }
    public decimal Amount { get; set; }

    /// <summary>Whether the R&D activity was commissioned under a contract.</summary>
    public bool IsContracted { get; set; }
    /// <summary>Required when the R&D activity was commissioned under a contract.</summary>
    public bool MarketTermsConfirmed { get; set; }
    /// <summary>True when any public financial aid funds the cost, including at group level.</summary>
    public bool HasPublicFinancialAid { get; set; }
    /// <summary>Accountant confirms the other requirements of ZKPO are met and evidence is retained.</summary>
    public bool OtherRequirementsConfirmed { get; set; }
    /// <summary>True where the R&D cost is included in the historical cost of a long-term intangible asset.</summary>
    public bool CapitalizedAsIntangibleAsset { get; set; }
    /// <summary>Supporting references to project file, contracts, timesheets, invoices or technical documents.</summary>
    public string? EvidenceReference { get; set; }

    public bool QualifiesForArt69Paragraph1 =>
        !CapitalizedAsIntangibleAsset &&
        !HasPublicFinancialAid &&
        OtherRequirementsConfirmed &&
        (!IsContracted || MarketTermsConfirmed);
}
