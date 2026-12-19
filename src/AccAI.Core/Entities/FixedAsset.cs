namespace AccAI.Core.Entities;

/// <summary>Tax depreciation categories of чл. 55 ЗКПО with their maximum annual rates.</summary>
public enum TaxCategory
{
    /// <summary>I: massive buildings, facilities, transmission devices, roads: 4%.</summary>
    I = 1,
    /// <summary>II: machines, production equipment: 30%.</summary>
    II,
    /// <summary>III: transport vehicles other than cars, road surfaces and runways: 10%.</summary>
    III,
    /// <summary>IV: computers, peripherals, software and rights to use it, mobile phones: 50%.</summary>
    IV,
    /// <summary>V: cars: 25%.</summary>
    V,
    /// <summary>VI: assets with a legally limited period of use: 100% divided by the years of the term, up to 33 1/3%.</summary>
    VI,
    /// <summary>VII: all other depreciable assets: 15%.</summary>
    VII,
}

/// <summary>Purpose that can qualify an asset for the 2027–2029 special tax depreciation (§ 49 ПЗР на ЗИДЗКПО, ДВ бр. 110/2026).</summary>
public enum AiHpcPurpose
{
    None = 0,
    /// <summary>Asset used for an AI system within Art. 3(1) of Regulation (EU) 2024/1689.</summary>
    ArtificialIntelligenceSystem = 1,
    /// <summary>High-performance computing equipment.</summary>
    HighPerformanceComputing = 2,
    /// <summary>Server infrastructure.</summary>
    ServerInfrastructure = 3,
}

public class FixedAsset
{
    public int Id { get; set; }
    public int CompanyId { get; set; }
    /// <summary>Inventory number.</summary>
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>20x for tangible or 21x for intangible assets.</summary>
    public int AssetAccountId { get; set; }
    public Account? AssetAccount { get; set; }
    /// <summary>241 or 242.</summary>
    public int AccumulatedAccountId { get; set; }
    /// <summary>603 by default.</summary>
    public int ExpenseAccountId { get; set; }
    public DateOnly AcquisitionDate { get; set; }
    /// <summary>Date put into use. Depreciation starts the month after it.</summary>
    public DateOnly InUseDate { get; set; }
    public decimal Cost { get; set; }
    public decimal SalvageValue { get; set; }
    public int UsefulLifeMonths { get; set; }
    public TaxCategory TaxCategory { get; set; } = TaxCategory.VII;
    /// <summary>
    /// True for a fully electric passenger car in category V. The 50% ceiling applies only
    /// when the car was acquired on or after 1 January 2026 (ЗКПО art. 55(8), §16).
    /// </summary>
    public bool IsElectricVehicle { get; set; }
    /// <summary>
    /// The accountant claims the special 2027–2029 regime (§ 49, ДВ бр. 110/2026): up to twice the category rate, at most 100%.
    /// Never set automatically; it applies only when every condition below is documented.
    /// </summary>
    public bool AiHpcRegime { get; set; }
    public AiHpcPurpose AiHpcPurpose { get; set; }
    /// <summary>Confirmed: the asset is new, unused and factory-fresh.</summary>
    public bool AiHpcNewAndUnused { get; set; }
    /// <summary>Confirmed: neither чл. 55, ал. 3 nor ал. 7 ЗКПО is applied to the asset.</summary>
    public bool AiHpcOtherRegimeNotApplied { get; set; }
    /// <summary>Technical characteristics that make the asset AI / HPC / server equipment (e.g. accelerators, FLOPS, rack servers).</summary>
    public string? AiHpcTechnicalSpecification { get; set; }
    /// <summary>Documents proving purpose and technical characteristics (specification, project, commissioning protocol).</summary>
    public string? AiHpcEvidenceReference { get; set; }
    /// <summary>Only for category VI, or a lower rate than the maximum. Percent per year.</summary>
    public decimal? TaxRateOverride { get; set; }
    /// <summary>Accumulated depreciation brought in from earlier software when the asset is registered mid-life.</summary>
    public decimal OpeningAccumulated { get; set; }
    public decimal OpeningTaxAccumulated { get; set; }
    /// <summary>The date the opening amounts are as of. Depreciation in AccAI starts the month after it.</summary>
    public DateOnly? OpeningDate { get; set; }
    public DateOnly? DisposedDate { get; set; }
    public int? DisposalEntryId { get; set; }
}

/// <summary>Marks that depreciation for a company and month was posted, so it never posts twice.</summary>
public class DepreciationRun
{
    public int Id { get; set; }
    public int CompanyId { get; set; }
    public int Year { get; set; }
    public int Month { get; set; }
    public int? JournalEntryId { get; set; }
    public decimal Amount { get; set; }
}
