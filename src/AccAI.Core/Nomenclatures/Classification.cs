using System.Globalization;

namespace AccAI.Core.Nomenclatures;

/// <summary>
/// Where a shipped nomenclature or normative table comes from. Every dataset names its official source, the original
/// file it was imported from with that file's SHA-256, its period of validity and when it was imported. The datasets
/// are never downloaded or replaced at start-up: a new version is imported with the scripts in tools/nomenclatures,
/// reviewed, shipped, and becomes usable only after a responsible person approves it.
/// </summary>
public sealed record DatasetManifest(
    string Kind,
    string Version,
    string? Classification,
    DateOnly ValidFrom,
    DateOnly? ValidTo,
    string SourceUrl,
    string OriginalFileName,
    string OriginalSha256,
    DateOnly ImportedAt,
    string Importer,
    string? Law,
    string? Gazette,
    string? Notes,
    /// <summary>SHA-256 of the shipped dataset file itself (what the program reads).</summary>
    string DatasetSha256,
    string ResourceName)
{
    public bool Covers(DateOnly date) => ValidFrom <= date && (ValidTo is null || ValidTo >= date);
    public string Period => $"{ValidFrom:dd.MM.yyyy} – {(ValidTo is { } to ? to.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) : "без крайна дата")}";
}

/// <summary>One code of a hierarchical classification (КИД, НКПД), with its official name and parent.</summary>
public sealed record ClassificationItem(
    string Code,
    string Name,
    string? ParentCode,
    string Level,
    int Depth,
    /// <summary>A code that may be assigned (КИД class, НКПД occupation); intermediate groups are not.</summary>
    bool IsAssignable,
    DateOnly ValidFrom,
    DateOnly? ValidTo)
{
    public bool Covers(DateOnly date) => ValidFrom <= date && (ValidTo is null || ValidTo >= date);
}

/// <summary>The outcome of checking a code against a classification for a date.</summary>
public sealed record CodeCheck(bool IsValid, ClassificationItem? Item, string? Error)
{
    public static CodeCheck Ok(ClassificationItem item) => new(true, item, null);
    public static CodeCheck Fail(string error, ClassificationItem? item = null) => new(false, item, error);
}

/// <summary>One version of a classification, loaded from a shipped dataset.</summary>
public sealed class Classification
{
    private readonly Dictionary<string, ClassificationItem> _byCode;

    public Classification(DatasetManifest manifest, string displayName, IReadOnlyList<ClassificationItem> items)
    {
        Manifest = manifest;
        DisplayName = displayName;
        Items = items;
        _byCode = new Dictionary<string, ClassificationItem>(StringComparer.Ordinal);
        foreach (var i in items)
            if (!_byCode.TryAdd(i.Code, i))
                throw new InvalidDataException($"{displayName}: дублиран код {i.Code} в {manifest.ResourceName}.");
    }

    public DatasetManifest Manifest { get; }
    public string DisplayName { get; }
    public IReadOnlyList<ClassificationItem> Items { get; }

    public ClassificationItem? Find(string code) => _byCode.GetValueOrDefault(code);

    public IEnumerable<ClassificationItem> Ancestors(ClassificationItem item)
    {
        var current = item;
        while (current.ParentCode is { } p && Find(p) is { } parent)
        {
            yield return parent;
            current = parent;
        }
    }

    /// <summary>Checks that the code exists, can be assigned and is in force on the date.</summary>
    public CodeCheck Check(string code, DateOnly date)
    {
        if (!Manifest.Covers(date))
            return CodeCheck.Fail($"Справочникът {DisplayName} ({Manifest.Version}) не е в сила към {date:dd.MM.yyyy} г.");
        if (Find(code) is not { } item)
            return CodeCheck.Fail($"Код {code} не съществува в {DisplayName} ({Manifest.Version}).");
        if (!item.IsAssignable)
            return CodeCheck.Fail($"Код {code} („{item.Name}“) е {item.Level.ToLowerInvariant()} в {DisplayName}, а не код, който може да се избере.", item);
        if (!item.Covers(date))
            return CodeCheck.Fail($"Код {code} („{item.Name}“) не е в сила към {date:dd.MM.yyyy} г.", item);
        return CodeCheck.Ok(item);
    }

    /// <summary>
    /// Search by code or by words of the name. A query of digits (dots and spaces ignored) matches code prefixes;
    /// otherwise every word must appear in the name. Only assignable codes in force on the date are returned.
    /// </summary>
    public IReadOnlyList<ClassificationItem> Search(string? query, DateOnly date, int limit = 30)
    {
        var q = (query ?? "").Trim();
        if (q.Length == 0) return [];
        var digits = new string(q.Where(char.IsDigit).ToArray());
        var isCode = digits.Length > 0 && q.All(c => char.IsDigit(c) || c is '.' or ' ');
        var words = q.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return Items
            .Where(i => i.IsAssignable && i.Covers(date))
            .Where(i => isCode
                ? new string(i.Code.Where(char.IsDigit).ToArray()).StartsWith(digits, StringComparison.Ordinal)
                : words.All(w => i.Name.Contains(w, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(i => isCode ? 0 : i.Name.StartsWith(q, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(i => i.Code, StringComparer.Ordinal)
            .Take(limit)
            .ToList();
    }
}
