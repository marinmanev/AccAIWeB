namespace AccAI.Core.Entities;

/// <summary>A client company whose books are kept in AccAI. One install can hold many companies.</summary>
public class Company
{
    public int Id { get; set; }
    /// <summary>The office whose books these are. Null only in databases without offices (tests, tools).</summary>
    public int? OfficeId { get; set; }
    public string Name { get; set; } = "";
    /// <summary>ЕИК / Булстат (9 or 13 digits).</summary>
    public string Eik { get; set; } = "";
    public bool IsVatRegistered { get; set; }
    /// <summary>ДДС номер, e.g. BG123456789. Empty when not VAT registered.</summary>
    public string? VatNumber { get; set; }
    public string Address { get; set; } = "";
    public string City { get; set; } = "";
    /// <summary>МОЛ (the company's legal representative).</summary>
    public string Manager { get; set; } = "";
    /// <summary>ISO currency code of the books. Bulgaria uses EUR from 1 January 2026.</summary>
    public string BaseCurrency { get; set; } = "EUR";
    public string PostCode { get; set; } = "";
    /// <summary>Main bank account of the company (required in SAF-T).</summary>
    public string? Iban { get; set; }
    /// <summary>Person who submits the VAT return and VIES declaration (ЕГН and name).</summary>
    public string VatSubmitterEgn { get; set; } = "";
    public string VatSubmitterName { get; set; } = "";
    /// <summary>True when the submitter is the legal representative (R), false for an authorised person (A).</summary>
    public bool VatSubmitterIsManager { get; set; } = true;
    /// <summary>
    /// ТЗПБ rate entered by hand. Used only while <see cref="AccidentRateIsManual"/> is set, as an explicit exception
    /// with a reason and legal basis; otherwise the rate comes from Appendix 2/2A of the State Social Security Budget
    /// Act by the main activity. Values entered before the official tables were introduced stay here unchanged.
    /// </summary>
    public decimal AccidentRate { get; set; } = 0.4m;
    /// <summary>The accountant applies <see cref="AccidentRate"/> instead of the official table (recorded in the regulatory journal).</summary>
    public bool AccidentRateIsManual { get; set; }
    /// <summary>Why the official ТЗПБ rate is not used.</summary>
    public string? AccidentRateManualReason { get; set; }
    /// <summary>Legal basis of the manual rate: act, article, appendix, row.</summary>
    public string? AccidentRateManualBasis { get; set; }
    public string? AccidentRateManualBy { get; set; }
    public DateTime? AccidentRateManualAt { get; set; }
    /// <summary>Код на основната икономическа дейност – a class of КИД-2025, kept as the 4 digits of Декларация образец 1 (e.g. 6201).</summary>
    public string ActivityCode { get; set; } = "";
    /// <summary>
    /// Пореден номер на основната икономическа дейност (Декларация образец 1, т. 12.3): the number of the row of
    /// Appendix 1/1A to the State Social Security Budget Act in which the main activity is determined.
    /// </summary>
    public string MainActivityNumber { get; set; } = "";
    /// <summary>
    /// Special status for the minimum insurable income under the notes to Appendices 1/1A of the State Social Security
    /// Budget Act: a specialised enterprise or cooperative of people with disabilities (note 2, 50 per cent of the МОД)
    /// or a budget enterprise (note 4, МОД not applied). Declared by the accountant with the document proving it; never
    /// inferred from the company's name or activity.
    /// </summary>
    public MinimumIncomeRegime MinimumIncomeRegime { get; set; }
    /// <summary>The proof of the status: register entry under the Persons with Disabilities Act, or the act making the company a budget enterprise.</summary>
    public string? MinimumIncomeRegimeEvidence { get; set; }
    public DateOnly? MinimumIncomeRegimeFrom { get; set; }
    public DateOnly? MinimumIncomeRegimeTo { get; set; }
    public string? MinimumIncomeRegimeSetBy { get; set; }
    public DateTime? MinimumIncomeRegimeSetAt { get; set; }

    /// <summary>The status in force on the date; outside its period the company is treated as an ordinary insurer.</summary>
    public MinimumIncomeRegime MinimumIncomeRegimeOn(DateOnly date) =>
        MinimumIncomeRegime != MinimumIncomeRegime.Standard && MinimumIncomeRegimeFrom is { } from && from <= date &&
        (MinimumIncomeRegimeTo is null || date <= MinimumIncomeRegimeTo) && !string.IsNullOrWhiteSpace(MinimumIncomeRegimeEvidence)
            ? MinimumIncomeRegime : MinimumIncomeRegime.Standard;

    public bool IsArchived { get; set; }

    // SAF-T Header/Ownership. Entered by the accountant from the company's actual group structure and NAP's description of
    // the codes; AccAI never fills them with the company's own data.
    /// <summary>SAF-T IsPartOfGroup code (1–5) as defined in NAP's SAF-T structure description.</summary>
    public int? SaftOwnershipCode { get; set; }
    public string? SaftUltimateOwnerNameBg { get; set; }
    public string? SaftUltimateOwnerUic { get; set; }
    public string? SaftUltimateOwnerNameForeignCyrillic { get; set; }
    public string? SaftUltimateOwnerNameForeignLatin { get; set; }
    /// <summary>ISO 3166-1 alpha-2 country of the ultimate owner.</summary>
    public string? SaftUltimateOwnerCountry { get; set; }

    public List<FiscalYear> FiscalYears { get; set; } = new();
}

public class FiscalYear
{
    public int Id { get; set; }
    public int CompanyId { get; set; }
    public Company? Company { get; set; }
    public int Year { get; set; }
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
    public bool IsClosed { get; set; }
    /// <summary>Entries dated on or before this date are locked even if the year is open (closed VAT months).</summary>
    public DateOnly? LockedUntil { get; set; }

    public bool Contains(DateOnly date) => date >= StartDate && date <= EndDate;
}

/// <summary>Status of the insurer for the minimum insurable income (notes 2 and 4 to Appendices 1/1A of ЗБДОО).</summary>
public enum MinimumIncomeRegime
{
    /// <summary>The МОД of the appendix applies in full.</summary>
    Standard = 0,
    /// <summary>Specialised enterprise, трудово-лечебна база or cooperative of people with disabilities under ЗХУ: 50 per cent of the МОД (note 2).</summary>
    SpecializedDisabilityEnterprise = 1,
    /// <summary>Budget enterprise within § 1, т. 1 ДР ЗСч: the МОД is not applied (note 4); Д1 т. 12.3 = 99.</summary>
    BudgetEnterprise = 2,
}
