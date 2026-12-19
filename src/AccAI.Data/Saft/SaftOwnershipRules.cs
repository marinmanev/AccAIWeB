using System.Text.RegularExpressions;
using AccAI.Core.Entities;

namespace AccAI.Data.Saft;

/// <summary>The values AccAI writes into Header/Ownership, or the reasons it cannot.</summary>
public sealed record SaftOwnershipValues(
    int Code, string UltimateOwnerNameCyrillicBG, string UltimateOwnerUICBG, string UltimateOwnerNameCyrillicForeign,
    string UltimateOwnerNameLatinForeign, string CountryForeign);

/// <summary>
/// Header/Ownership as defined in NAP's Приложение № 2, SAF-T_BG_Structure_Definition_V_1.0.3.xlsx, sheet "5. Structures",
/// rows S.O.1–S.O.11 (SHA-256 e5ca32b5…a2a8, downloaded 19.12.2026 from nra.web.egov.bg/bg/documents/5270).
/// <list type="bullet">
/// <item>S.O.1 IsPartOfGroup: 1 централа на местна група, 2 централа на мултинационална група, 3 част от местна група,
/// 4 част от мултинационална група, 5 не.</item>
/// <item>Codes 3 and 4: S.O.8–S.O.11 are mandatory. When there is one ultimate parent, either the Bulgarian elements (S.O.7–S.O.8)
/// or the foreign ones (S.O.9–S.O.11) are filled and the other side gets "00".</item>
/// <item>Codes 1, 2 and 5: S.O.8–S.O.11 get "00" (two zeros).</item>
/// </list>
/// What the sheet does not say: the value of S.O.7 UltimateOwnerNameCyrillicBG for codes 1, 2 and 5 (the note gives "00" only for
/// S.O.8–S.O.11, while the XSD requires S.O.7). AccAI does not fill it: the accountant enters it, and the point stays
/// NeedsNRAClarification (<see cref="SaftOpenQuestions.Ownership"/>).
/// </summary>
public static class SaftOwnershipRules
{
    public const string Zero = "00";

    public static readonly IReadOnlyDictionary<int, string> Codes = new Dictionary<int, string>
    {
        [1] = "Централа на местна група",
        [2] = "Централа на мултинационална група",
        [3] = "Част от местна група",
        [4] = "Част от мултинационална група",
        [5] = "Не",
    };

    public static bool IsPartOfAGroupUnderAParent(int code) => code is 3 or 4;

    private static bool Has(string? s) => !string.IsNullOrWhiteSpace(s) && s.Trim() != Zero;

    /// <summary>Problems with the ownership data entered for the company; empty when the file can be written.</summary>
    public static List<string> Problems(Company c)
    {
        var p = new List<string>();
        if (c.SaftOwnershipCode is not int code || !Codes.ContainsKey(code))
        {
            p.Add("SAF-T: код за принадлежност към група (IsPartOfGroup, 1–5)");
            return p;
        }
        var own = new[] { c.Name, c.Eik }.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).ToList();
        bool IsOwn(string? s) => s is not null && own.Contains(s.Trim(), StringComparer.OrdinalIgnoreCase);

        if (IsPartOfAGroupUnderAParent(code))
        {
            var bg = Has(c.SaftUltimateOwnerNameBg) || Has(c.SaftUltimateOwnerUic);
            var foreign = Has(c.SaftUltimateOwnerNameForeignCyrillic) || Has(c.SaftUltimateOwnerNameForeignLatin) || Has(c.SaftUltimateOwnerCountry);
            if (!bg && !foreign)
                p.Add("SAF-T: при код 3 или 4 се попълва крайното предприятие майка – българско (наименование и ЕИК) или чуждестранно (наименование на кирилица и латиница и държава)");
            if (bg && !(Has(c.SaftUltimateOwnerNameBg) && Has(c.SaftUltimateOwnerUic)))
                p.Add("SAF-T: за българско крайно предприятие майка се попълват и наименование, и ЕИК");
            if (foreign && !(Has(c.SaftUltimateOwnerNameForeignCyrillic) && Has(c.SaftUltimateOwnerNameForeignLatin) && Has(c.SaftUltimateOwnerCountry)))
                p.Add("SAF-T: за чуждестранно крайно предприятие майка се попълват наименование на кирилица, на латиница и държава");
            if (Has(c.SaftUltimateOwnerCountry) && !Regex.IsMatch(c.SaftUltimateOwnerCountry!.Trim(), "^[A-Z]{2}$"))
                p.Add("SAF-T: държавата на чуждестранното предприятие майка е двубуквен код по ISO 3166-1 (напр. DE)");
            if (IsOwn(c.SaftUltimateOwnerNameBg) || IsOwn(c.SaftUltimateOwnerUic))
                p.Add("SAF-T: при код 3 или 4 фирмата е част от група и не може да е собственото си крайно предприятие майка");
        }
        else if (string.IsNullOrWhiteSpace(c.SaftUltimateOwnerNameBg))
        {
            p.Add("SAF-T: UltimateOwnerNameCyrillicBG (S.O.7) – Приложение № 2 не посочва стойност при код 1, 2 или 5; въведете я сами (NeedsNRAClarification)");
        }
        return p;
    }

    /// <summary>The values to write. Call only when <see cref="Problems"/> is empty.</summary>
    public static SaftOwnershipValues Values(Company c)
    {
        var code = c.SaftOwnershipCode!.Value;
        string V(string? s) => Has(s) ? s!.Trim() : Zero;
        if (!IsPartOfAGroupUnderAParent(code))
            return new(code, c.SaftUltimateOwnerNameBg!.Trim(), Zero, Zero, Zero, Zero);
        return new(code, V(c.SaftUltimateOwnerNameBg), V(c.SaftUltimateOwnerUic), V(c.SaftUltimateOwnerNameForeignCyrillic),
            V(c.SaftUltimateOwnerNameForeignLatin), V(c.SaftUltimateOwnerCountry));
    }
}
