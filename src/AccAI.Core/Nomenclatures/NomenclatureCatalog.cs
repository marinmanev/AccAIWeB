using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using AccAI.Core.Payroll;

namespace AccAI.Core.Nomenclatures;

/// <summary>The normative tables of one State Social Security Budget Act.</summary>
public sealed record SocialSecurityAct(DatasetManifest Manifest, IReadOnlyList<MinimumIncomeTable> MinimumIncome, IReadOnlyList<AccidentRateTable> AccidentRates);

/// <summary>
/// The official nomenclatures and normative tables shipped with AccAI as embedded datasets (Nomenclatures/Data/*.json).
/// Each version has its own validity period. A date outside every loaded version is refused; nothing falls back to
/// another version or year. Whether a version may be used in this installation is decided by its approval record
/// (see NomenclatureService); this class only reads the shipped files.
/// </summary>
public static class NomenclatureCatalog
{
    public const string KidKind = "KID";
    public const string NkpdKind = "NKPD";
    public const string ZbdooKind = "ZBDOO";

    private static readonly Lazy<Loaded> Data = new(Load);

    public static IReadOnlyList<DatasetManifest> Manifests => Data.Value.Manifests;
    public static IReadOnlyList<Classification> KidVersions => Data.Value.Kid;
    public static IReadOnlyList<Classification> NkpdVersions => Data.Value.Nkpd;
    public static IReadOnlyList<SocialSecurityAct> SocialSecurityActs => Data.Value.Acts;

    public static Classification? KidFor(DateOnly date) => Only(KidVersions, k => k.Manifest.Covers(date), "КИД", date);
    public static Classification? NkpdFor(DateOnly date) => Only(NkpdVersions, k => k.Manifest.Covers(date), "НКПД", date);

    /// <summary>The State Social Security Budget Act whose period covers the date, or null. Never the latest act for a later date.</summary>
    public static SocialSecurityAct? SocialSecurityActFor(DateOnly date) => Only(SocialSecurityActs, a => a.Manifest.Covers(date), "ЗБДОО", date);

    /// <summary>
    /// The one version whose period covers the date. No version → null (the caller stops the calculation). Two versions
    /// covering the same date are a defect of the shipped data: AccAI refuses to choose one rather than taking the
    /// last, so a later file can never silently replace an earlier one for a date both claim.
    /// </summary>
    public static T? Only<T>(IEnumerable<T> versions, Func<T, bool> covers, string what, DateOnly date) where T : class
    {
        var hits = versions.Where(covers).Take(2).ToList();
        if (hits.Count > 1)
            throw new RegulatoryDataMissingException($"Два или повече справочника „{what}“ са в сила към {date:dd.MM.yyyy} г. Изчислението е спряно, " +
                                                     "докато не остане само една версия за периода.");
        return hits.FirstOrDefault();
    }

    public static IEnumerable<MinimumIncomeTable> MinimumIncomeTables => SocialSecurityActs.SelectMany(a => a.MinimumIncome);
    public static IEnumerable<AccidentRateTable> AccidentRateTables => SocialSecurityActs.SelectMany(a => a.AccidentRates);

    public static MinimumIncomeTable? MinimumIncomeTableFor(DateOnly date) => Only(MinimumIncomeTables, t => t.Info.Covers(date), "МОД", date);
    public static AccidentRateTable? AccidentRateTableFor(DateOnly date) => Only(AccidentRateTables, t => t.Info.Covers(date), "ТЗПБ", date);

    /// <summary>КИД code in the form of the classification ("62.01") from the form kept for Декларация образец 1 ("6201").</summary>
    public static string KidClassCode(string? activityCode)
    {
        var digits = new string((activityCode ?? "").Where(char.IsDigit).ToArray());
        return digits.Length == 4 ? digits[..2] + "." + digits[2..] : (activityCode ?? "").Trim();
    }

    /// <summary>The four digits written in Декларация образец 1 for a КИД class ("62.01" → "6201").</summary>
    public static string KidD1Code(string kidClass) => new(kidClass.Where(char.IsDigit).ToArray());

    /// <summary>
    /// The qualification group (column 1–9 of Appendix 1/1A) of an НКПД occupation. Note 3 of the appendices says the
    /// group is determined by the structure of НКПД (Приложение 2 към Заповед № РД01-931/27.12.2010 г.), and the nine
    /// column headings are the nine classes of НКПД; so the group is the class (first level) the occupation belongs
    /// to, read from the classification's hierarchy, not guessed from the code's text. Class 0 (armed forces) has no
    /// column. Returns null with a reason when no group applies.
    /// </summary>
    public static (int? Group, string? Error) QualificationGroup(Classification nkpd, ClassificationItem occupation)
    {
        var root = nkpd.Ancestors(occupation).LastOrDefault() ?? occupation;
        if (root.Depth != 1 || !int.TryParse(root.Code, out var cls))
            return (null, $"Длъжност {occupation.Code} няма клас в НКПД.");
        if (cls is < 1 or > 9)
            return (null, $"Длъжност {occupation.Code} е от клас {root.Code} „{root.Name}“, за който приложението към ЗБДОО няма квалификационна група.");
        return (cls, null);
    }

    private sealed record Loaded(IReadOnlyList<DatasetManifest> Manifests, IReadOnlyList<Classification> Kid, IReadOnlyList<Classification> Nkpd, IReadOnlyList<SocialSecurityAct> Acts);

    private static Loaded Load()
    {
        var asm = typeof(NomenclatureCatalog).Assembly;
        var manifests = new List<DatasetManifest>();
        var kid = new List<Classification>();
        var nkpd = new List<Classification>();
        var acts = new List<SocialSecurityAct>();
        foreach (var name in asm.GetManifestResourceNames().Where(n => n.Contains(".Nomenclatures.Data.") && n.EndsWith(".json")).Order())
        {
            byte[] bytes;
            using (var s = asm.GetManifestResourceStream(name)!)
            using (var ms = new MemoryStream()) { s.CopyTo(ms); bytes = ms.ToArray(); }
            using var doc = JsonDocument.Parse(bytes);
            var root = doc.RootElement;
            var manifest = ReadManifest(root.GetProperty("manifest"), Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), name);
            manifests.Add(manifest);
            switch (manifest.Kind)
            {
                case KidKind: kid.Add(ReadClassification(root, manifest, "КИД-2025", "Клас")); break;
                case NkpdKind: nkpd.Add(ReadClassification(root, manifest, "НКПД-2011", "Длъжност")); break;
                case ZbdooKind: acts.Add(ReadAct(root, manifest)); break;
                default: throw new InvalidDataException($"Непознат вид справочник {manifest.Kind} в {name}.");
            }
        }
        return new Loaded(manifests, kid.OrderBy(k => k.Manifest.ValidFrom).ToList(), nkpd.OrderBy(k => k.Manifest.ValidFrom).ToList(),
            acts.OrderBy(a => a.Manifest.ValidFrom).ToList());
    }

    private static DateOnly Date(string s) => DateOnly.ParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static string? Str(JsonElement e, string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static DatasetManifest ReadManifest(JsonElement m, string sha, string resource) => new(
        Str(m, "kind")!, Str(m, "version")!, Str(m, "classification"), Date(Str(m, "validFrom")!),
        Str(m, "validTo") is { } to ? Date(to) : null, Str(m, "sourceUrl")!, Str(m, "originalFileName")!, Str(m, "originalSha256")!,
        Date(Str(m, "importedAt")!), Str(m, "importer") ?? "", Str(m, "law"), Str(m, "gazette"), Str(m, "notes"), sha, resource);

    private static Classification ReadClassification(JsonElement root, DatasetManifest manifest, string displayName, string assignableLevel)
    {
        var items = new List<ClassificationItem>();
        var levels = new List<string>();
        foreach (var i in root.GetProperty("items").EnumerateArray())
        {
            var level = Str(i, "level")!;
            if (!levels.Contains(level)) levels.Add(level);
            items.Add(new ClassificationItem(Str(i, "code")!, Str(i, "name")!, Str(i, "parent"), level, levels.IndexOf(level) + 1,
                level == assignableLevel,
                Str(i, "validFrom") is { } f ? Date(f) : manifest.ValidFrom,
                Str(i, "validTo") is { } t ? Date(t) : manifest.ValidTo));
        }
        return new Classification(manifest, displayName, items);
    }

    private static SocialSecurityAct ReadAct(JsonElement root, DatasetManifest manifest)
    {
        var mods = new List<MinimumIncomeTable>();
        var rates = new List<AccidentRateTable>();
        foreach (var t in root.GetProperty("tables").EnumerateArray())
        {
            var info = new NormativeTableInfo(manifest.Law ?? "", manifest.Gazette ?? "", Str(t, "article")!, Str(t, "appendix")!,
                Date(Str(t, "validFrom")!), Date(Str(t, "validTo")!), Str(t, "currency") ?? Str(t, "unit") ?? "", manifest.Version,
                manifest.SourceUrl, manifest.OriginalSha256);
            if (Str(t, "kind") == "MOD")
            {
                var groups = t.GetProperty("groups").EnumerateArray().Select(g => g.GetString()!).ToList();
                var rows = t.GetProperty("rows").EnumerateArray().Select(r => new MinimumIncomeRow(
                    r.GetProperty("row").GetInt32(), Str(r, "sections")!, Str(r, "kidText")!, Str(r, "name")!,
                    r.GetProperty("selectors").EnumerateArray().Select(s => new MinimumIncomeSelector(
                        Str(s, "include")!, s.GetProperty("exclude").EnumerateArray().Select(x => x.GetString()!).ToList(),
                        Str(s, "requires"), s.GetProperty("forbids").EnumerateArray().Select(x => x.GetString()!).ToList())).ToList(),
                    r.GetProperty("amounts").EnumerateArray().Select(a => a.ValueKind == JsonValueKind.Null ? (decimal?)null
                        : decimal.Parse(a.GetString()!, CultureInfo.InvariantCulture)).ToList())).ToList();
                mods.Add(new MinimumIncomeTable(info, groups, rows));
            }
            else
            {
                var rows = t.GetProperty("rows").EnumerateArray().Select(r => new AccidentRateRow(r.GetProperty("row").GetInt32(),
                    Str(r, "code")!, Str(r, "name")!, decimal.Parse(Str(r, "rate")!, CultureInfo.InvariantCulture))).ToList();
                rates.Add(new AccidentRateTable(info, rows));
            }
        }
        return new SocialSecurityAct(manifest, mods, rates);
    }

    /// <summary>Thrown text when a dataset needed for a date is not loaded.</summary>
    public static RegulatoryDataMissingException Missing(string what, DateOnly date) => new(
        $"Няма зареден официален справочник „{what}“, който да е в сила към {date:dd.MM.yyyy} г. Изчислението е спряно; " +
        "импортирайте официалния файл и го одобрете (виж docs/NOMENCLATURES.md).");
}
