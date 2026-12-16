namespace AccAI.Core.Entities;

public class Contact
{
    public int Id { get; set; }
    public int CompanyId { get; set; }
    public string Name { get; set; } = "";
    /// <summary>True for a natural person (identified by ЕГН), false for a legal entity (ЕИК).</summary>
    public bool IsPerson { get; set; }
    /// <summary>ЕИК for companies or ЕГН for people. May be empty for foreign contacts.</summary>
    public string? Eik { get; set; }
    public string? VatNumber { get; set; }
    public string Country { get; set; } = "BG";
    public string City { get; set; } = "";
    public string Address { get; set; } = "";
    public string Manager { get; set; } = "";
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? Iban { get; set; }
    public bool IsCustomer { get; set; }
    public bool IsSupplier { get; set; }
    public bool IsActive { get; set; } = true;

    public bool IsEu => Countries.IsEuMember(Country) && Country != "BG";
}

public static class Countries
{
    private static readonly HashSet<string> Eu = new(StringComparer.OrdinalIgnoreCase)
    {
        "AT","BE","BG","CY","CZ","DE","DK","EE","ES","FI","FR","GR","HR","HU","IE","IT",
        "LT","LU","LV","MT","NL","PL","PT","RO","SE","SI","SK",
    };

    public static bool IsEuMember(string isoCode) => Eu.Contains(isoCode);
}
