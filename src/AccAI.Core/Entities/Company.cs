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
    /// <summary>Contribution rate for work accidents (ТЗПБ), 0.4% to 1.1% by economic activity.</summary>
    public decimal AccidentRate { get; set; } = 0.4m;
    /// <summary>Код на икономическа дейност (КИД-2025) for Декларация образец 1.</summary>
    public string ActivityCode { get; set; } = "";
    /// <summary>Пореден номер на основната икономическа дейност на осигурителя (2 digits, Декларация образец 1, т. 12.3).</summary>
    public string MainActivityNumber { get; set; } = "";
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
